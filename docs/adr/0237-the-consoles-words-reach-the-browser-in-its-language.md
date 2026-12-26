# ADR-0237 — The console's words reach the browser in its language

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:** NFR-UX-002 (user-facing strings externalised for localisation), NFR-UX-001 (the language of the page and of its parts, WCAG 3.1.1 and 3.1.2)
**Related:** [ADR-0031](0031-exception-messages-are-resources.md) (every message a resource; [Amendment 98](0031-exception-messages-are-resources.md#amendment-98-2026-12--the-pseudo-localised-run)'s pseudo-localised build; [Amendment 110](0031-exception-messages-are-resources.md#amendment-110-2026-12--the-pseudo-localised-run-reaches-the-agents-mail), after which only the web console is read by no run), [ADR-0036](0036-local-web-console.md) (the console, its page self-contained in the assembly; [Amendment 57](0036-local-web-console.md#amendment-57-2026-12--a-part-said-in-another-language-says-so), the language of its parts), [ADR-0073](0073-a-browser-suite-for-the-console.md) (the console's page read in a real browser)

**Built:** §1 to §4, and §6: the link past the bar and the bar itself ([Building it](#building-it), step 1), then the Notices view, with a word's holes and how long ago something happened ([Amendment 1](#amendment-1-2026-12--the-notices-view-with-holes-and-times)), then the Jobs view, with counts and the helpers its neighbours share ([Amendment 2](#amendment-2-2026-12--the-jobs-view-a-helper-said-where-it-stands-and-counts)), then the Snapshots view, with lists and spans of time ([Amendment 3](#amendment-3-2026-12--the-snapshots-view-lists-and-spans)), then the Diagnostics view, with the configuration's spellings ([Amendment 4](#amendment-4-2026-12--the-diagnostics-view-and-the-configurations-spellings)), then the Maintenance view, with the receipts' words ([Amendment 5](#amendment-5-2026-12--the-maintenance-view-and-the-receipts-words)), then the Overview's frame, a part smaller than a view ([Amendment 6](#amendment-6-2026-12--the-overviews-frame-a-part-smaller-than-a-view)), then a set's card's frame ([Amendment 7](#amendment-7-2026-12--a-sets-card-its-frame)), then a set's destinations, the last of the Overview, whose region is now marked and named by a word ([Amendment 8](#amendment-8-2026-12--a-sets-destinations-and-the-overview-wholly-moved)), then the Configuration view, the last of the seven ([Amendment 9](#amendment-9-2026-12--the-configuration-view-and-every-view-moved)), then the first of the dialogs, what the set editor says a set is ([Amendment 10](#amendment-10-2026-12--what-the-set-editor-says-a-set-is)), then the set editor whole ([Amendment 11](#amendment-11-2026-12--the-set-editor-said-whole)), then a set's save and the toasts and reports it raises ([Amendment 12](#amendment-12-2026-12--a-sets-save-and-the-toasts-and-reports-it-raises)), then a destination's dialog and the folder picker ([Amendment 13](#amendment-13-2026-12--a-destinations-dialog-and-the-folder-picker)), then the peers' dialogs ([Amendment 14](#amendment-14-2026-12--the-peers-dialogs-and-a-word-typed-to-confirm)), then the Maintenance view's confirmations and what its actions answer ([Amendment 15](#amendment-15-2026-12--the-maintenance-views-confirmations-and-what-its-actions-answer)), then a job's dialog, its reports and the passphrase gate ([Amendment 16](#amendment-16-2026-12--a-jobs-dialog-its-reports-and-the-passphrase-gate)), then what the views' other actions answer ([Amendment 17](#amendment-17-2026-12--what-the-views-other-actions-answer)), then letting a restore or a receipt go ([Amendment 18](#amendment-18-2026-12--letting-a-restore-or-a-receipt-go-and-what-a-kept-restore-did-not-restore)), then making a set write-only, finding a destination's backups and adopting one ([Amendment 19](#amendment-19-2026-12--making-a-set-write-only-finding-a-destinations-backups-and-adopting-one)), then what the page says when nothing answers, its title, and the service settings' save ([Amendment 20](#amendment-20-2026-12--what-the-page-says-when-nothing-answers-its-title-and-the-service-settings-save)), then the page that asks for its key, the sign-in screen and the setup ceremony ([Amendment 21](#amendment-21-2026-12--the-page-that-asks-for-its-key-the-sign-in-screen-and-the-setup-ceremony)), then the restore wizard's first five steps ([Amendment 22](#amendment-22-2026-12--the-restore-wizards-first-five-steps)) and its review ([Amendment 23](#amendment-23-2026-12--the-restore-wizards-review-its-plan-its-run-and-its-result)), then the snapshot browser and what a kept plan and a resume say before the wizard opens ([Amendment 24](#amendment-24-2026-12--the-snapshot-browser-and-what-a-kept-plan-and-a-resume-say-before-the-wizard-opens)), then what removing a set says, with the page's ways of writing English gone ([Amendment 25](#amendment-25-2026-12--what-removing-a-set-says-and-the-pages-ways-of-writing-english-gone)). No part of the page writes its own English. §5 is decided and built by [ADR-0238](0238-a-request-is-answered-in-the-language-its-caller-reads.md). Last, the page is declared in its words' language, and no part said from them marks its own ([Amendment 26](#amendment-26-2026-12--the-page-is-declared-in-its-words-language)).

---

## Context

Every message the product raises behind the console is a resource ([ADR-0031](0031-exception-messages-are-resources.md)), and every project's words are counted. The pseudo-localised build reads them. The command line's verbs, the service, the agent and its mail each run in the `qps-ploc` culture and owe nothing ([Amendment 110](0031-exception-messages-are-resources.md#amendment-110-2026-12--the-pseudo-localised-run-reaches-the-agents-mail)).

What no run reads is the web console's page. Its host's own words are resources (ADR-0031 Amendments 69 to 71). The page, `index.html` and `app.js`, about 8 300 lines between them, writes all of its words itself, in English, and declares itself English. [ADR-0036](0036-local-web-console.md)'s language of parts rests on that.

The page has constraints of its own:
- It is self-contained in the console's assembly: no build step, no package manager, nothing fetched from elsewhere (ADR-0036 §5).
- Its content policy allows script from its own origin only, and no inline script.
- It is a module, run once the markup is parsed.
- The person reading it is at the browser, which names the languages they read in every request's `Accept-Language`. The service and the console's host run as the machine's processes, in its culture, which can differ.

## Decision

### 1. The page's words are a resx of their own

The words the page says are `Resources/Page.resx` in the web project, beside `Strings.resx`, which holds the messages the host writes. A translator gets one kind of file for the whole product, and a translation's satellite assembly carries both.

Each word is keyed by where it stands and what it says, such as `Shell_HoldUpdates` or `View_Jobs`. A comment says where on the page a translator finds it. No accessor is generated, since no code in the assembly says these words.

`eng/generate-resources.py` writes `Page.qps-ploc.resx` as it writes each `Strings.qps-ploc.resx`, and its check holds it.

### 2. The host gives the page its words in the browser's language

The host answers `/words.js` with a module of two exports: the language chosen, and every word of `Page.resx` in it. The language is the first the browser names that the build has words for:
- in the order of the browser's weights, languages of one weight in the order written;
- never one it gives a weight of nothing;
- a regional tag taking its language's words, as `fr-CA` would take `fr`'s;
- English for a tag that is English, and when nothing the browser names has words, or it names nothing.

A language has words when its own resources hold them. The resource lookup keeps the set it fell back to under each culture it fell back through, so a culture once said in English answers with the English set; that is not words of its own.

A word the chosen language lacks is given in English. The answer is asked for again at each load. It says it varies with `Accept-Language`, so a cache does not hand one language's words to a browser that asked for another.

### 3. The page names its words by key

`app.js` imports the module, which is resolved before a line of the script runs, so nothing is drawn before the words are there.

- Markup names a word on show with `data-say`, a control's name with `data-say-label` (its title and accessible name alike), and a region's accessible name with `data-say-aria`. The script fills them at boot.
- Script says a word with `word(key)`.
- A key the words lack is said as the key. A test holds that this never happens, and that every word in `Page.resx` is said.

A word with a hole takes `{0}`, `{1}` as the messages in `Strings.resx` do, so a translator may reorder them. No word moved so far has one; the first that does builds the filling.

> **Done 2026-12** ([Amendment 1](#amendment-1-2026-12--the-notices-view-with-holes-and-times)): `word(key, …)` fills a word's holes by position, and the Notices view's words are the first to have them.

### 4. The page's language is declared where its words are

While English is most of the page, the page stays declared English. Each part said from the words carries their language in its own `lang` (WCAG 3.1.2, [ADR-0036 Amendment 57](0036-local-web-console.md#amendment-57-2026-12--a-part-said-in-another-language-says-so)). Where the words are English, nothing is marked.

A part is marked whole only where every word in it is the words', or a name: the product's, the machine's, or the person's signed in. Once the last view moves, the page itself takes the words' language and the parts' marks go. The page's title is the page's, so it moves then too, with the views' names it is made of.

> **Amended 2026-12** ([Amendment 1](#amendment-1-2026-12--the-notices-view-with-holes-and-times)): the title names the view on show as its region is named, so a moved view's name is said in the words from the slice that moves it. The title's frame, around the name, still moves last.

> **Done 2026-12** ([Amendment 26](#amendment-26-2026-12--the-page-is-declared-in-its-words-language)): the page is declared in its words' language, and no part said from them carries a mark of its own. A part in another language says which.

### 5. What the service says is not decided here

The page shows what the service and the host answer as they came: refusals, a job's lines, a notice. The contract carries no language, and both speak in their own process's culture. A person reading the console in one language may read the service's words in another. On a page declared in the words' language, those would be parts in another language, unmarked. This record does not decide it ([What remains](#what-remains)).

> **Decided 2026-12** ([ADR-0238](0238-a-request-is-answered-in-the-language-its-caller-reads.md)): a request names its caller's language, and the service and the console's host answer in it. What was said before anyone asked is to be marked with the language it was said in.

> **Built 2026-12** ([ADR-0238](0238-a-request-is-answered-in-the-language-its-caller-reads.md)): each part that record names is marked with the language it was said in, or as of a language not known. The page then takes its words' language ([Amendment 26](#amendment-26-2026-12--the-page-is-declared-in-its-words-language)).

### 6. The parts move a few at a time, each read by a run in the pseudo culture

The first part moved is the shell: the link past the bar, and the bar itself, with the sections' names, the connection's words and each control's name.

`Web.DomTests/ShellPseudoLocalisedDomTests` opens the console in a browser asking for `qps-ploc`. It reads the shell with the service reachable, with updates held and with the service unreachable, through the shared reading ([ADR-0031 Amendment 102](0031-exception-messages-are-resources.md#amendment-102-2026-12--the-pseudo-localised-run-reaches-the-service)). No word is cut short, and none is English the page wrote.

Each later slice moves a view, and a run reads it.

## Consequences

- Each load of the page makes one more request, answered from the resources the host has loaded.
- The page cannot start without its words: if `/words.js` fails, nothing runs. The same host serves it from the same assembly as the page.
- A language translated in part mixes English into its parts, marked as the translation's language.
- A translator works in `Page.resx` beside `Strings.resx`, and touches no JSON or script.
- Tests that read the page's English keep working, since a browser naming no language is given English.

## Alternatives considered

- **The page asks for its words as JSON once it starts.** It would draw before it had them, or wait at boot for a second round trip. A static import has the words in place before the first line runs.
- **The host writes the words into `index.html`.** Most of the page's words are written by its script, which would need them anyway.
- **A JSON module imported with an import attribute.** A browser that does not know the attribute refuses the whole module, so the console would not start in it.
- **The language of the machine the console runs on.** The person reading is at the browser, and need not be the person who installed the service. The browser says what they read.
- **The browser chooses from a list of languages the host publishes.** That is one more request, and the host's resource lookup already falls back from a regional culture to its language.

## Building it

1. **§1 to §4, and the shell.** The tests:
   - the host gives English to a browser naming no language, and every word in the pseudo culture to one asking for it;
   - a language without words is passed over for the next one named, English named first wins whatever English was said before, the weights decide the order, a refused language is never given, and a tag no culture answers to is passed over;
   - the answer is asked for each time, and varies with the language;
   - every key the page names is in `Page.resx`, and every word there is named;
   - the link past the bar and the bar write no words of their own, and each is marked as a part;
   - a browser asking for `qps-ploc` reads the shell with no word cut short and none in English, marked as the pseudo culture's while the page is declared English; one naming no language reads it in English, unmarked.
2. **Each view in turn**, with its region's name and a run that reads it.

   > **2026-12:** the Notices view done ([Amendment 1](#amendment-1-2026-12--the-notices-view-with-holes-and-times)), then the Jobs view ([Amendment 2](#amendment-2-2026-12--the-jobs-view-a-helper-said-where-it-stands-and-counts)), then the Snapshots view ([Amendment 3](#amendment-3-2026-12--the-snapshots-view-lists-and-spans)), then the Diagnostics view ([Amendment 4](#amendment-4-2026-12--the-diagnostics-view-and-the-configurations-spellings)), then the Maintenance view ([Amendment 5](#amendment-5-2026-12--the-maintenance-view-and-the-receipts-words)), then the Overview's frame ([Amendment 6](#amendment-6-2026-12--the-overviews-frame-a-part-smaller-than-a-view)), then a set's card's frame ([Amendment 7](#amendment-7-2026-12--a-sets-card-its-frame)), then a set's destinations, the Overview's last ([Amendment 8](#amendment-8-2026-12--a-sets-destinations-and-the-overview-wholly-moved)), then the Configuration view ([Amendment 9](#amendment-9-2026-12--the-configuration-view-and-every-view-moved)): every view is moved.
3. **The page itself**: its title, the stale banner and its age, and the gates. The page then takes the words' language.

   > **2026-12:** done. The title's frame and the stale banner moved by [Amendment 20](#amendment-20-2026-12--what-the-page-says-when-nothing-answers-its-title-and-the-service-settings-save), and the gates by [Amendment 21](#amendment-21-2026-12--the-page-that-asks-for-its-key-the-sign-in-screen-and-the-setup-ceremony). Last came the page's own language ([Amendment 26](#amendment-26-2026-12--the-page-is-declared-in-its-words-language)).

> **2026-12:** step 1 done.

## What remains

- Every view, the gates (the console's key, set-up and sign-in), dialogs, toasts, the stale banner, and how the page says an age or a size.
- The page's title, and the page's own language.
- §5: the service's words, in a language of their own.

> **2026-12:** nothing remains. Every part has moved ([Amendment 25](#amendment-25-2026-12--what-removing-a-set-says-and-the-pages-ways-of-writing-english-gone)), §5 is built by ADR-0238, and the page takes its words' language ([Amendment 26](#amendment-26-2026-12--the-page-is-declared-in-its-words-language)).

## Amendment 1 (2026-12) — the Notices view, with holes and times

The second part moved is the Notices view, the smallest of the seven. It is the first part whose words have holes, and the first to say how long ago something happened.

**Decision.**

- **A word's holes are filled by position.** `word(key, …)` puts each value it is given into `{0}`, `{1}` and so on, wherever the translation puts them. A hole with no value stays as written. What a word says is text, and a template escapes it as it escapes anything else.
- **Each key is written as one.** A test finds the words the page says by reading `word("…")` and the markup's attributes, so the script never chooses a key at run time: a choice between two words is two calls.
- **How long ago is said in the words.** `ago()` says "just now", "5 min ago", "3 h ago" and "3 d ago" from the words, and "never" for a moment that has not happened. A part moved to the words uses it. `rel()`, which says the same in English, stays for the parts still writing their own, so no unmoved English sentence holds a translated time. It goes when the last of them moves. The same holds for every helper that writes words.

  > **Amended 2026-12** ([Amendment 2](#amendment-2-2026-12--the-jobs-view-a-helper-said-where-it-stands-and-counts)): a helper is said in the words where it stands. `rel()` says its words for every part, its English unchanged, and `ago()` is gone; no translation is added until every part has moved, so no unmoved sentence can hold a translated time.
- **Dates and numbers are the browser's.** A moment's date, in a notice's title, is formatted by the browser in its own locale, as before. It is the platform's to say, as the platform's refusal is in a restore's receipt ([ADR-0031 Amendment 28](0031-exception-messages-are-resources.md#amendment-28-2026-12--what-a-restore-receipt-says-of-an-item-and-why-a-run-wrote-nothing-are-resources)).
- **A notice's message is the service's**, shown as it came (§5).
- **The view is a part.** Its section is marked with the words' language and named by a word (`View_Notices`, the word the bar names it by). The title names the view on show by its region's name, so the Notices view's title says its name in the words now; §4 is amended to say so.

**What moved.** 19 words: the view's lead, its buttons, its two empty states, when a notice was raised and acknowledged, and how long ago in five forms. Page.resx holds 35.

**What holds it.**

- `Web.DomTests/NoticesPseudoLocalisedDomTests` opens the Notices view in a browser asking for `qps-ploc`. It shows a notice of every kind with a button of its own, for a person in the owner's role, raised just now and 5 minutes, 3 hours and 3 days ago. It reads them waiting, then with the history, and then each empty state. No word is cut short and none is English the page wrote; the notices' messages are set aside as the service's, and the dates as the browser's. The view is marked with the pseudo culture while the page is declared English. A browser naming no language reads it in English, unmarked, with its title.
- `Web.Tests/ConsolePageWordsTests` holds the Notices view's section to be marked as a part and named by a word.
- **The red** was 154 English words in the view, and the section naming itself in English.
- **Eleven mutants put back a fault each**, and each failed a test:
  - a word's holes left unfilled;
  - minutes ago said in English, and hours counted in minutes;
  - the heading, the history's button, the empty state of a history with nothing in it, a claim's button and when a notice was acknowledged, each in English;
  - every word said as its key;
  - the view not marked as a part, and its region named in English.

**What remains.** The other six views, their regions' names, the title's frame, the gates, dialogs, toasts and the stale banner. The Notices view's actions still say their refusals in toasts, which move with the toasts.

## Amendment 2 (2026-12) — the Jobs view, a helper said where it stands, and counts

The third part moved is the Jobs view: its history of settled runs and a card for each running job. It says through six helpers its neighbours share: how long ago, a size, a job's state, the estimate of time left, the rate, and what a finishing job is doing.

**What was found.** [Amendment 1](#amendment-1-2026-12--the-notices-view-with-holes-and-times) kept `rel()` in English for the parts not yet moved, and gave a moved part a worded twin of it, so no unmoved English sentence would hold a translated time. Twinning each of the six would keep two of every helper until the last part moves. And no translation of `Page.resx` exists: until one does, only the pseudo culture has words, and only the runs that read moved parts ask for it.

**Decision.**

- **A helper is said in the words where it stands.** How long ago, when next, a size, a job's state, the estimate, the rate and the finishing line say their words for every part that calls them, and their English is unchanged. `ago()` is gone, and Amendment 1 is amended.
- **No translation of `Page.resx` is added until every part has moved** (§6). An unmoved English sentence then never holds a translated time or size in any language a person can choose.
- **A word that says a count has a form for each plural category** its language has, keyed `<key>_<category>` as Unicode's plural rules name them (zero, one, two, few, many, other). English has one and other. The category is chosen in the words' language, and a form the words lack is said as other. A count beside a unit's abbreviation (min, h, s, MiB) is said by a word of its own, without forms. The view now says "1 file so far" where it said "1 file(s) so far".
- **A word inside markup takes markup in its holes.** `wordHtml(key, …)` escapes the word's text and puts each hole's markup in as given, so a count stays bold within a sentence a translator may reorder.
- **A size's number is the browser's and its unit a word**, since a language may abbreviate a mebibyte its own way. The number keeps one decimal below 100 and none from there, as before, now in the browser's locale; so does the estimate's hours.
- **A job's detail is the service's**, shown as it came (§5). A job's identity, a snapshot's and a set's name are names.

**What moved.** 67 words: the view's lead, its empty state, its history's heading, columns and the name of each row's button, every line of a live card, sixteen job states, the estimate in five forms, the rate in two, six units of size, and when something next happens in four. `Page.resx` holds 102.

**What holds it.**

- `Web.DomTests/JobsPseudoLocalisedDomTests` opens the Jobs view in a browser asking for `qps-ploc` with sixteen running jobs and six settled ones, one in each state the view shows. It reads the cards before the estimate has settled, then six seconds on, with a job stored at ten mebibytes a second to each of almost done, seconds, minutes and hours left, and one handling ten files a second. Then it reads a cancel commanded and the empty view. No word is cut short and none is English the page wrote; the jobs' details are set aside as the service's, the runs' dates as the browser's, and the jobs' identities and the set's name as names. The view is marked with the pseudo culture while the page is declared English. A browser naming no language reads it in English, unmarked, a count of one in the singular.
- `Web.Tests/ConsolePageWordsTests` reads a counted word's key from `counted(…)` and `countedHtml(…)` and holds its one and other forms to be in `Page.resx`, and holds the Jobs view's section to be a marked part named by a word.
- `Web.Tests/ConsoleProgressScriptTests` names the words for scanning and for files a second where it named their English.
- **The red** was 264 English words in the view, and "1 file so far" read "1 file(s) so far".
- **Seventeen mutants put back a fault each**, and each failed a test:
  - every count said in its other form;
  - seconds, hours and almost done left, and an estimate not yet settled, each in English;
  - files a second, and a size's unit, in English;
  - a failed run's state, a cancelled job's badge, the history's outcome column, the name of a run's button, a paused job's line, files so far, the identities a finishing job records and the empty view, each in English;
  - a size's number given no decimal where it has one;
  - the view not marked as a part.

  The cancelled badge's mutant first survived: the run read the card while the cancel was in flight, before the answer redrew it. It now waits for the card the answer draws.

**What remains.** Five views, their regions' names, the title's frame, the gates, dialogs, toasts and the stale banner.

## Amendment 3 (2026-12) — the Snapshots view, lists and spans

The fourth part moved is the Snapshots view: every snapshot with how it was captured, how far its machine's clock stood from its peer's, and whether its capture time fits or its deletion waits, and above them the restores left unfinished. It is the first part to say a list of names, and the first to say a span of time in more than one unit.

**Decision.**

- **A list is parted as the words' language parts one**, through the browser's list formatting in that language, with no "and": its items are names, or clauses of their own. English reads "vault, offsite" as before. The copies a deletion waits on are a list, and so is a run's description and how it writes.
- **A span of time is said a unit at a time.** Each of days, hours, minutes and seconds is a word, as a count beside a unit's abbreviation is ([Amendment 2](#amendment-2-2026-12--the-jobs-view-a-helper-said-where-it-stands-and-counts)), and a span of two units is a word of its own that orders them, so a language may put the smaller first.
- **A choice the service makes is said whole for each answer it gives.** A run that renames or overwrites a file in its way is said in a sentence for each, and an answer from a newer service, which this page does not know, is put in a sentence as it came. So is a direction a capture time is out of step that the page does not know, and the number of a way of capture it does not know. A way of capture's name is the specification's term in English, and a translator says each as a different promise.
- **A run is described in the words where it is described**, as a helper is (Amendment 2): the dialogs that resume a run or let it go say the same description.
- A capture's date and a run's are the browser's. A snapshot's and a run's identity, a set's and a destination's name and a folder are names.

**What moved.** 49 words: the view's lead, its filter, its columns, its empty state, the two badges and three buttons of a row, four ways of capture and one not known, the clock in step, behind and ahead, four units of a span and their pair, three capture times out of step, two deletions pending, the card of restores left unfinished with its three buttons, and a run's description in eight parts. `Page.resx` holds 151.

**What holds it.**

- `Web.DomTests/SnapshotsPseudoLocalisedDomTests` opens the Snapshots view in a browser asking for `qps-ploc` with two sets and six snapshots, one for each way of capture and one that names none, complete and partial, a clock in step, one 1 min 30 s behind, one 6 min 40 s ahead and one 2 d 3 h behind, each capture time out of step and a deletion of each kind. Four restores are left unfinished: in place and renaming, to where its files came from and overwriting, with an answer the page does not know, and with none. It reads them, then the view filtered to a set with no snapshot. No word is cut short and none is English the page wrote. Each choice of a list is read apart from the next. The view is marked with the pseudo culture while the page is declared English. A browser naming no language reads it in English, unmarked.
- `Web.Tests/ConsolePageWordsTests` holds the Snapshots view's section to be a marked part named by a word.
- `Web.Tests/ConsoleSnapshotClockScriptTests` and `Web.Tests/ConsoleSnapshotImplausibleTimeScriptTests` name the words for the clock and for a capture time out of step where they named their English.
- **The red** was 180 English words in the view, and the section naming itself in English.
- **Twenty mutants put back a fault each**, and each failed a test:
  - the heading, a way of capture, a way the page does not know, a clock in step, a unit of a span, a direction the page does not know, a deletion every copy has let go, when a run began, what it holds, the Actions column's name, a badge and the empty view, each in English;
  - a span's two parts joined by a space, and a run's overwrite said as the service's token;
  - the direction turned round, a list said with an "and", and a run's set and its writing in place left unsaid;
  - the view not marked as a part, and its region named in English.

**What remains.** Four views (Overview, Configuration, Maintenance and Diagnostics), their regions' names, the title's frame, the gates, dialogs, toasts and the stale banner. The Snapshots view's dialogs, to browse, restore and delete a snapshot and to run a kept plan, move with the dialogs.

## Amendment 4 (2026-12) — the Diagnostics view, and the configuration's spellings

The fifth part moved is the Diagnostics view: the level the service logs at, where its records go, the bundle to send to whoever is helping, and the records themselves. It is the first part to print the configuration's own spellings beside its words.

**Decision.**

- **The configuration's spellings are said as written.** A level's name (trace to none), a category's name, `config.json` and `ring_capacity` are what a person types into the configuration and the service takes as written, so the view prints them so. Each stands in a word's hole: "{0} and above" puts a level where a language puts it.
- **A record is the log's.** Its message, its category and its exception are shown as the service logged them, as a log line is the log's in every other run ([ADR-0031 Amendment 98](0031-exception-messages-are-resources.md#amendment-98-2026-12--the-pseudo-localised-run)). Its time is the browser's.
- **The ring's size and the files kept are counts**, each with a form for each plural category ([Amendment 2](#amendment-2-2026-12--the-jobs-view-a-helper-said-where-it-stands-and-counts)). The view now says "1 record" where it said "1 records".
- **The arrow between a category and its level** keeps its glyph, and the word for it is its accessible name. The overrides in force are a list, parted as the words' language parts one ([Amendment 3](#amendment-3-2026-12--the-snapshots-view-lists-and-spans)).

**What moved.** 36 words: the view's lead, the level card's heading, lead, labels, button and the overrides in force, the card on where the records go in each of its states, the bundle's card with its warning on paths, and the records' filter, button, dropped and empty lines and columns. `Page.resx` holds 187.

**What holds it.**

- `Web.DomTests/DiagnosticsPseudoLocalisedDomTests` opens the Diagnostics view in a browser asking for `qps-ploc` with two overrides in force, a durable file and two records, one with its exception and one dropped before them. It reads that, then the bundle with paths ticked, then the view cleared, then the ring alone, a capacity of one, and the view before the service has answered. No word is cut short and none is English the page wrote; the configuration's spellings and the log's words are set aside, and the records' times as the browser's. Each choice of a list and each line is read apart from the next. The view is marked with the pseudo culture while the page is declared English. A browser naming no language reads it in English, unmarked, a capacity of one in the singular.
- `Web.Tests/ConsolePageWordsTests` holds the Diagnostics view's section to be a marked part named by a word.
- **The red** was 753 English words in the view, "1 record" read "1 records", and the section named itself in English.
- **Sixteen mutants put back a fault each**, and each failed a test:
  - the heading, the level card's lead, the arrow's name, the ring alone, waiting for the service, the warning on paths, a level and above, records dropped, nothing at this level, a column and the level's button, each in English;
  - the files kept and the ring's records each said in one form only;
  - the ring's sequences turned round;
  - the view not marked as a part, and its region named in English.

**What remains.** Three views (Overview, Configuration and Maintenance), their regions' names, the title's frame, the gates, dialogs, toasts and the stale banner. What setting a level and downloading the bundle answer is said in toasts, which move with the toasts.

## Amendment 5 (2026-12) — the Maintenance view, and the receipts' words

The sixth part moved is the Maintenance view: its cards to verify, sync and run retention, the card that describes the service, and the two cards of what is filed here, the peers' receipts and the restores' receipts. It is the first part to say what a service sends as a token in words of the page's own.

**Decision.**

- **A receipt's kind, role and state, and a restore's outcome, are words**, one for each the service gives: deletion and replication, destination and commander, verified, signature invalid and unreadable, and complete, partial, failed and cancelled. One from a newer service, which this page does not know, is shown as it came, as a run's answer to a file in its way is ([Amendment 3](#amendment-3-2026-12--the-snapshots-view-lists-and-spans)).
- **A depth's name is the command line's spelling**, said as written in a word's hole: locator, digest and records, and probe, sample and full. A person who reads the console and then types the verb finds the same word, as with the configuration's spellings ([Amendment 4](#amendment-4-2026-12--the-diagnostics-view-and-the-configurations-spellings)).
- **What became of a restore's files is said a count at a time**, each with a form for each plural category ([Amendment 2](#amendment-2-2026-12--the-jobs-view-a-helper-said-where-it-stands-and-counts)), and listed as the words' language lists ([Amendment 3](#amendment-3-2026-12--the-snapshots-view-lists-and-spans)). The parts English sets apart with a semicolon are joined by a word of their own, so a language parts them its own way. A copy that gave part of what a run read is a word with its size and its name. A replication receipt's objects are counted too, so the card says "holds 1 object" where it said "1 objects".
- **A receipt's problem is the service's**, shown as it came (§5). A requirement's or a record's number in a lead stays as written.

**What moved.** 107 words, counting each plural form: the view's lead, the four cards of actions with their labels, choices and buttons, the service's card with its rows, badges and buttons, the receipts card with its columns, kinds, roles, states and summaries, and the restores card with its columns, outcomes, counts and buttons. `Page.resx` holds 294.

**What holds it.**

- `Web.DomTests/MaintenancePseudoLocalisedDomTests` opens the Maintenance view in a browser asking for `qps-ploc`, the remote binding on and an owner signed in. It shows seven receipts and six restores:
  - each kind, role and state of receipt, and one in a state the page does not know;
  - deletions with and without objects not held, and replications holding one object and forty;
  - restores in each outcome, one the page does not know, and one that will not read;
  - every count of what became of a run's files, and what it read from two other copies.

  It reads that, then both cards empty with the binding off, and then both cards while their answers are held. No word is cut short and none is English the page wrote; the receipts' problems, the tokens the page does not know, the depths' spellings and the names are set aside, and the dates as the browser's. The view is marked with the pseudo culture while the page is declared English. A browser naming no language reads it in English, unmarked, one object in the singular.
- The English run enters the view again before it reads the lists of sets and destinations: drawn before the sets arrive, the view lists none until it is drawn again. That is how the view has always behaved, and this amendment leaves it so.
- `Web.Tests/ConsolePageWordsTests` holds the Maintenance view's section to be a marked part named by a word. `Web.Tests/ConsoleReceiptsScriptTests` and `Web.Tests/ConsoleRestoreReceiptsScriptTests` name the words' keys where they named their English.
- **The red** was 472 English words in the view, "1 object" read "1 objects", and the section named itself in English.
- **Twenty-five mutants put back a fault each**, and each failed a test:
  - the heading, a depth, a destination's depth, every destination, the binding off, the restart, a receipt's kind, role and state, the arrow's name, an outcome, files found in place, the earlier versions, a further copy read from, the restores shown, the receipts being read and the files not restored, each in English;
  - a state and an outcome the page does not know left unsaid;
  - the objects held said in one form only;
  - what a destination did not hold, and the files among those restored, left unsaid;
  - what a run read parted from its counts by a comma;
  - the view not marked as a part, and its region named in English.

  The mutant that left an unknown outcome unsaid first survived: the run's folder held the same word, so the row said it anyway. Each outcome is now read in its own column.

**What remains.** Two views (Overview and Configuration), their regions' names, the title's frame, the gates, dialogs, toasts and the stale banner. The Maintenance view's actions answer in dialogs and toasts, which move with them.

## Amendment 6 (2026-12) — the Overview's frame, a part smaller than a view

The Overview view is the largest of the seven: each backup set's card, drawn through some twenty helpers, says how every destination stands. It moves in slices, and its frame moves first: the heading, the lead, the view waiting for the service's first answer, the view with no set configured, and the notes on the background window and the limits in force.

**Decision.**

- **A part smaller than a view is marked where it is drawn.** `inWords()` gives a moved element the words' language when it differs from the page's, as a part marked in the markup is given it at boot (§4). The view's own region is marked and named by a word only once all of it has moved, so its name, and the title that names the view on show ([Amendment 1](#amendment-1-2026-12--the-notices-view-with-holes-and-times)), stay English until then: a region declared in one language would otherwise hold English the page wrote.
- **What the service says a window or a limit is**, as text ("22:00–06:00", "4 MiB/s", "25%"), is the service's, put in a word's hole as it came (§5). The limits are a list, parted as the words' language parts one ([Amendment 3](#amendment-3-2026-12--the-snapshots-view-lists-and-spans)), and the word for shut keeps its bold through a hole of its own.

**What moved.** 12 words: the waiting state, the lead in each of its two forms, the empty state and its way to Configuration, the window open and shut, and the limits on reads, a destination's transfers and the processors. `Page.resx` holds 306.

**What holds it.**

- `Web.DomTests/OverviewPseudoLocalisedDomTests` opens the Overview in a browser asking for `qps-ploc` three times: before the service has answered, with no set configured, the window open and every kind of limit, and with a set, the window shut and no limit. It reads each part said in the words, seven in all, with no word cut short and none English the page wrote; the service's texts and the names are set aside. Each part is marked with the pseudo culture, while the view, its set's card and the page are not. A browser naming no language reads the same parts in English, unmarked.
- `Web.Tests/ConsoleBackgroundLimitsScriptTests` names the processors' limit's word where it named its English.
- **The red** was no part of the view said in the words.
- **Fifteen mutants put back a fault each**, and each failed a test:
  - no part marked with the words' language, and the empty card or the lead left unmarked;
  - the heading, waiting, when and where observed, no sets, the way to create one, the lead, the window open, shut, the limits, a transfer limit and the processors' limit, each in English;
  - the window's note run into what goes before it.

**What remains.** The Overview's set cards and the Configuration view, the regions' names of both, the title's frame, the gates, dialogs, toasts and the stale banner.

## Amendment 7 (2026-12) — a set's card, its frame

A set's card on the Overview moves in two slices: its frame first, then the stack of its destinations' rows. The frame is the card's collapsed row (the set's name, its glance word or a live run's, the counts of changed files and of online-only ones missed, the circle) and, opened, its derived state with what that state means, its run line (the folders it backs up, its next run or that it has none, what its next backup takes, when it last walked in full and when it next does, its verification), the lines on online-only files missed or left to their provider and on why it read live, a live run's row, the card's actions, and the line for a set with no destination.

**Decision.**

- **Each part of a card is marked where it is drawn** ([Amendment 6](#amendment-6-2026-12--the-overviews-frame-a-part-smaller-than-a-view)): the collapsed row and each line and row of the opened card. The card itself is not marked, nor its destinations' stack, which has not moved, nor the service's warnings, which are its own words.
- **A sentence a count changes is a word for each form it takes.** Where the page joined pieces of English by count ("1 online-only file was not downloaded by the last backup; it keeps the version backed up before", "…: 1 keeps the version backed up before, 2 are not in it at all"), each whole sentence is a counted word, and a sentence that counts two things takes the second's counted words in its holes. The punctuation that joins two sentences, or a clause to the one before, is a word's too ("{0}. {1}", "{0}, {1}", "{0}; the next backup walks in full"), so a language parts them as it does.
- **The glance groups by key.** Protected and verified name one word, captured and degraded another, so the never-merge rules of NFR-OPS-002 are held by the keys a state names rather than by its English.
- **What the service said is its own.** Why the next backup walks in full, the provider's words on a file not downloaded or a folder not listed, the file or folder named, and why the last backup read live are put in holes as they came (§5); a date is the browser's to format.
- A live run's scan and how far it is are said with the Jobs view's words for them ([Amendment 2](#amendment-2-2026-12--the-jobs-view-a-helper-said-where-it-stands-and-counts)).

**What moved.** 70 words in 88 forms: the four glance words; the six derived states and what each means; the collapsed row's eight (a live run's two, the circle's, and the counts and their titles); the run line's five; seven for what the next backup takes; the full walk's six; the online-only files' and folders' ten sentences and the five that hold them; the lines on files left to their provider and on reading live; a live run's three; the card's five actions, the walk's title and the one a running set gives them; and the line for a set with no destination. `Page.resx` holds 394.

**What holds it.**

- `Web.DomTests/SetCardPseudoLocalisedDomTests` opens the Overview in a browser asking for `qps-ploc` on eleven sets: one in each of the six derived states, between them every form of what the next backup takes, of the full walk and of the online-only files and folders missed, a set that leaves its online-only files to their provider and one that read live, and five with a backup running (starting, scanning, with no plan yet, finishing, and counted). It reads each part of each card said in the words, with no word cut short and none English the page wrote; the service's texts, the dates and the names are set aside. Each part is marked with the pseudo culture, while each card, a destination's stack and the service's warning are not. A browser naming no language reads the same cards in English, unmarked, each sentence whole.
- `Web.DomTests/OverviewPseudoLocalisedDomTests` reads the view's frame alone, a card's parts being read by the test above.
- `Web.Tests/ConsoleProgressScriptTests` names the glance's keys and the live run's word where it named their English.
- **The red** was no part of a card said in the words.
- **Twenty-three mutants put back a fault each**, and each failed a test:
  - the collapsed row, the actions, the live row, the read-live line, the not-fetched line or the empty stack's line left unmarked;
  - a glance word, a state's meaning, the folders, the next run, the changed count's title, a running set's walk title, a folder's kept count and the online-only lines' choice, each in English;
  - captured grouped as healthy;
  - every changed file said to be downloaded, the stored counts in each other's place, a full walk due said as next, the last full walk dropped where none is next, the coverage as a fraction, a run starting or finishing said as backing up, and a listing's failure said as a download's.
- **What the reading cannot see.** It finds English by its letters, so punctuation the page wrote itself between two words (a full stop again in place of the word that joins two sentences) reads the same in the pseudo culture; the English test holds what each sentence says.

**What remains.** A set's destinations' rows, the Configuration view, the regions' names of both views, the title's frame, the gates, dialogs, toasts and the stale banner.

## Amendment 8 (2026-12) — a set's destinations, and the Overview wholly moved

A set's card has one part left: the stack of its destinations' rows. Each row says, collapsed, the destination's name, its kind, where it stands, the badges for a seed owed and for a store that restores nothing, its priority and its one caption; and, opened, its full backup, the bytes it holds, its failure domain, its possession and the proofs it rests on, its restore drill, its proof of new backups, its deep verify, what its store was asked, when it last synced, and the notes on metadata held only in an archival tier and on catching up. With them moved the Overview holds no English the page wrote.

**Decision.**

- **The Overview is marked as a whole.** Its region is marked and named by a word, as each wholly moved view is ([Amendment 1](#amendment-1-2026-12--the-notices-view-with-holes-and-times)), so the title names it in the words too. Its parts no longer mark themselves: the marks [Amendment 6](#amendment-6-2026-12--the-overviews-frame-a-part-smaller-than-a-view) gave each part while the view held English were for a view part moved, and the helper that drew them goes with them. A view that moves in parts after this marks its parts the same way while it does.
- **A destination's state, failure domain and possession are words.** Each is a token of the service's (`in-sync`, `same-site`, `unprovable (accepted)` and the rest), said through a word whose English is the token as it reads now; one the page does not know is shown as it came, as a receipt's tokens are ([Amendment 5](#amendment-5-2026-12--the-maintenance-view-and-the-receipts-words)). Its kind is the configuration's spelling, and stays one ([Amendment 4](#amendment-4-2026-12--the-diagnostics-view-and-the-configurations-spellings)).
- **What the service said stays its own:** a drill's failure and its stated limit, the object a store holds archived, a blob's name and a backup's identity are put in holes as they came. So are the command line's verb that reads a destination in full (`verify-destination`) and the prefix the data blobs are stored under (`blobs/data/`), which a person types or matches as written.
- **A count is a count.** The rows said "file(s)", "day(s)", "time(s)" and "blob(s)" where a count could be one; each is a counted word now, so English says "1 day" and "3 files" ([Amendment 2](#amendment-2-2026-12--the-jobs-view-a-helper-said-where-it-stands-and-counts)).
- An optional clause that follows another in one line, the files a destination lacks after what it holds, carries its own separator in its word and is put in its host's hole, or nothing.

**What moved.** 91 words in 115 forms: the five states and the two reasons drawn in their place; the badges, the priority and its title; the full backup's four; the caption's four actions, its five forms and the clause for the files a destination lacks; the opened row's nine labels, the drill's button and its title, and the bytes held; the four failure domains and four possession tokens; the three proofs possession rests on; the drill's eight; the deep verify's fourteen; the requests' seven; the proof of new backups' ten; the three of the archived note and the one of catching up. `Page.resx` holds 509.

**What holds it.**

- `Web.DomTests/DestinationRowPseudoLocalisedDomTests` opens the Overview in a browser asking for `qps-ploc` on ten destinations of three sets, once the Configuration view has named one's priority: between them every state and reason, every form of the caption, a run writing there, finishing there and not writing there, every failure domain and possession token, each tier, every form of the drill, of the deep verify, of the requests and of the proof of new backups, and a store holding metadata archived with a since and without. It reads the view whole, with no word cut short and none English the page wrote; the service's texts, the dates, the spellings and the names are set aside. The view is marked with the pseudo culture and named by a word, and no part inside marks itself. A browser naming no language reads every row in English, a count of one in the singular, unmarked.
- `Web.DomTests/OverviewPseudoLocalisedDomTests` and `Web.DomTests/SetCardPseudoLocalisedDomTests` read the view, and each set's card, whole, where they read the parts that marked themselves; a card's destination there is proven, a token the page knows.
- `Web.Tests/ConsolePageWordsTests` holds the Overview's region as a moved view's. `Web.Tests/ConsoleDestinationCardTests` and `Web.Tests/ConsoleProgressScriptTests` name the rows' words by key where they named their English, and a drill's failure and limit as holes of a word escaped whole. `Web.DomTests/NewBackupProofDomTests` reads "3 files" where it read "3 file(s)".
- **The red** was every row said in English, and the English twin stopped at its first count said in full.
- **Twenty-six mutants put back a fault each**, and each failed a test:
  - the view not marked, named in English, or with a part still marking itself;
  - a state, a tier, the caption's holding, a label, the drill's button, a stall's count, the cadence, a request's operation, a backup named by its identity, the passes left, the catching-up note, the tick's meaning and the priority's title, each in English;
  - a failure domain or possession shown as its token;
  - the files not backed up dropped, a run not writing there said as backing up, a sealed drill said as restored, the bytes a drill read dropped, the verb's name said as a word, the requests' window without its start, a failed proof said as one under way, and the archived note without its since.

**What remains.** The Configuration view and its region's name, the title's frame, the gates, dialogs, toasts and the stale banner. The Overview learns a destination's priority only from the destinations the Configuration view asked for, as it did before.

## Amendment 9 (2026-12) — the Configuration view, and every view moved

The Configuration view is the seventh and last view: its heading and lead; the backup sets with their retention in short, their schedule and their rules; the destinations, with the defects and missing keys the service reports of them; the service's own settings; the pairings; the replicas stored here and who may claim each back; and the invites to pair. The set editor and the forms the view's buttons open are dialogs, not the view, and move with the dialogs.

**Decision.**

- **The view moves whole**, so its region is marked and named by a word ([Amendment 1](#amendment-1-2026-12--the-notices-view-with-holes-and-times)). Every view now is.
- **An example the configuration's grammar reads is its spelling.** The window, rate, share and sizes a field's label and placeholder give as examples ("22:00-06:00", "40 MiB/s", "25%", "256 MiB", "0 B", "1 GiB"), and a field's default, are put in holes as written, so a translated label still shows what the field accepts ([Amendment 4](#amendment-4-2026-12--the-diagnostics-view-and-the-configurations-spellings)). So are a set's schedule, a destination's kind and address, and a setting's value.
- **A pairing's and an invite's role is a word over the service's token**, as a destination's failure domain is ([Amendment 8](#amendment-8-2026-12--a-sets-destinations-and-the-overview-wholly-moved)); one the page does not know is shown as it came. An address's defect is the service's words.
- **A set's rules are counted** ("1 include rule"), where the view said "rule(s)"; the retention said in short ("7d/4w/12m/≥3/30d deleted") is a word for each part, so a language spells its own units, and the slashes between them are the view's.
- **The loading card goes.** The body is drawn from what the console holds the moment the view opens, so the card was replaced before it could be seen, and a word for it would be said to nobody.

**What moved.** 82 words in 84 forms: the lead; seven for a set's retention in short; three pairing roles; eleven of the service's settings; a set's schedule, its two rule counts, the arrow's meaning and its three buttons; six of a destination's defects and missing keys, its derived failure domain and its button to find backups; the pairing's button; seven of the replicas stored here; the invites' four; and thirty-three headings, buttons, titles, column headings and empty states. `Page.resx` holds 593.

**What holds it.**

- `Web.DomTests/ConfigurationPseudoLocalisedDomTests` opens the view in a browser asking for `qps-ploc` twice: with nothing configured, and with two sets kept and not kept, scheduled and not, counting rules; four destinations of every kind, with a defect in an address, an object store with no key and one with no credential, a lapsed signature and a failure domain declared and derived; the service's settings with a width not yet running; two pairings; a replica claimable and one held awaiting acknowledgement; and invites pending, redeemed and expired. It reads the view whole, placeholders included, with no word cut short and none English the page wrote; the service's words, the configuration's spellings, the names and the dates are set aside. The view is marked with the pseudo culture and named by a word, and no part inside marks itself. A browser naming no language reads every part in English, a count of one in the singular, unmarked.
- `Web.Tests/ConsolePageWordsTests` holds the Configuration view's region as a moved view's, and `Web.Tests/ConsolePairingScriptTests` names the replicas' heading by its key.
- **The red** was the view in English, and the English twin stopping at its first rule count said in full.
- **Twenty-seven mutants put back a fault each**, and each failed a test:
  - the view not marked, or named in English;
  - the lead, a retention, a retention's unit, a field's label, a placeholder, the pool's note, the rules' count, a schedule's lead, the arrow's meaning, a lapsed signature's note, a derived domain, a claim's title, an invite redeemed, a column heading, the actions' column, the way to add a set's title, a destination's button and the replicas' lead, each in English;
  - a declared domain or a role shown as its token;
  - the weekly said as daily, an example's spelling said as a word, a missing key said as a missing credential, who may claim said the other way, and an expired invite said as expiring.
- **Two first survived, and the test was tightened for each:** a role shown as its token passed because the test had listed the tokens among the names it sets aside, and a retention's unit in English is a single letter, which the reading does not take for a word, so the test also holds the retention's chip to no letter the page wrote.

**What remains.** The page title's frame; the dialogs, the set editor with its tree, rules and adoption among them; the gates; toasts; and the stale banner. Opened before the service has answered, the view shows its empty states until the answers arrive, as it did before.

## Amendment 10 (2026-12) — what the set editor says a set is

The dialogs move next, the set editor's first. What it says a set is reads in three places: an existing set's summary, a row for each part of the set with the button that changes it; the note on the new-set wizard's steps of what Create leaves as it stands; and an adoption's preview of the set an archive recorded. The three say a schedule and a retention the same way, so they move together. The rest of the editor (each part's dialog, the wizard's steps, the folder tree, the rules and the destinations' choices) and the adoption's other dialogs do not move yet.

**Decision.**

- **Each part is marked where it is drawn** ([Amendment 6](#amendment-6-2026-12--the-overviews-frame-a-part-smaller-than-a-view)): the summary and the preview whole, the wizard's note, and the heading of the dialog a part of the set is changed in, which is the summary row's label too. The dialog itself is not marked: the toasts are drawn inside it while it is open, and they are not yet moved.
- **A schedule is said a unit at a time.** Every so many minutes, hours or days is a counted word for each unit. Daily at a time is a word with the time as written. A form the page does not read is shown as it came ([Amendment 4](#amendment-4-2026-12--the-diagnostics-view-and-the-configurations-spellings)).
- **A retention is said a clause at a time.** The versions kept are listed as the words' language lists, each later clause is joined to the sentence by a word, and the counts are counted. The destinations that keep by policies of their own are counted after it.
- **The adoption's lines keep their column.** Each label is a word, and each value starts two spaces past the longest label in the words' language. What the service says of the archive is its own.
- **A new name is a sentence of its own.** The preview's lead is one word for an archive taken back under the name it recorded and another for a name the person chose, so a language orders the two names as it says them.
- **What only a new set showed goes.** A new set is made in the wizard, so the summary's heading and button for one were never drawn. The wizard's note has no word for a new set that stages, since none does ([ADR-0233](0233-every-set-ships-straight-to-its-destinations.md)).

**What moved.** 70 words in 78 forms:
- six of a schedule;
- nine of a retention;
- twenty-one of the summary;
- the names of seven parts of a set, each a row's label and its dialog's heading;
- seven of the wizard's note;
- twenty of the preview.

`Page.resx` holds 671.

**What holds it.**

- `Web.DomTests/SetSummaryPseudoLocalisedDomTests` opens the summaries of seven sets in a browser asking for `qps-ploc`. Between them the sets are:
  - scheduled every few minutes, hours or days, daily at a time, by hand, or in a form of their own;
  - walked in full by default or on a schedule;
  - with folders or none, rules or none, and destinations or none;
  - kept by every rule, by some or by none, with one override or two;
  - at a priority or by default, shipped straight or staged, with online-only files left and a volume snapshot taken;
  - and one with no name.

  The test changes a part and opens each part's dialog. It walks the new-set wizard to read its note with exclusions and without. No word is cut short, and none is English the page wrote; the configuration's spellings and the names are set aside. Each part is marked with the pseudo culture and nothing inside it marks itself, while the wizard's own words carry no mark. A browser naming no language reads every part in English, a count of one in the singular, unmarked.
- `Web.DomTests/AdoptionPreviewPseudoLocalisedDomTests` previews two archives in the same browser:
  - one that recorded folders here and not here, a schedule, rules, a retention and several backups, adopted under a new name;
  - one that recorded no folder, no schedule, no retention and one backup.

  The service's words are set aside. Its English twin holds each line's column.
- `Web.Tests/ConsoleAdminScriptTests` names the schedule's and the retention's words by their keys.
- **The red** was the summary unmarked and in English, and the preview with no region of its own.
- **Forty-nine mutants put back a fault each**, and each failed a test:
  - the summary, a part's heading, the wizard's note or the preview not marked;
  - a manual schedule, minutes, a time of day, the default full walk, the versions kept, the weekly versions, the fewest backups, everything kept, the overrides, the changed mark, a row's label, the schedule's row, nothing selected, an exclusion, online-only files, a priority, the default priority, a set with no name, a row's button, a part's heading, the wizard's note, no exclusion, the retention and the full walk left, the preview's heading, a recorded path, a path's field's name, no folders, a line's label, the backups held, the newest backup, a column heading, the standing's column's name and the confirm, each in English;
  - hours said as days, a schedule of its own said as manual, the daily versions said as weekly, a day said as days, a filter said as an exclusion, the shape said the other way, changes to discard said as none, a new name left unsaid, the two names said the other way, a folder here said as not, and the values out of their column.
- **What the reading cannot see**: the word that joins a retention's clauses is punctuation, as [Amendment 7](#amendment-7-2026-12--a-sets-card-its-frame) found; the English tests hold each sentence.

**What remains.** The set editor's part dialogs, its wizard's steps, its folder tree, its rules and its destinations' choices; the adoption's other dialogs; the other dialogs; the page title's frame; the gates; toasts; and the stale banner.

## Amendment 11 (2026-12) — the set editor said whole

The rest of the set editor moves:
- the dialog each part of a set is changed in;
- the new-set wizard's frame and steps;
- the folder tree, and what its ticks select;
- the rules, a filter's and an exclusion's;
- the destinations to choose, with a retention of their own;
- what the service says of the set as it is changed: its defects, its warnings and the schedule's next runs;
- what a volume snapshot would give each folder;
- the comparison of what a backup would capture with the last backup.

What is not moved is the set's save, the confirm step an edit to the folders or rules opens, and the toasts.

**Decision.**

- **The editor is marked as one region.** The element a part's dialog or the wizard is drawn in carries the words' language, so a part's heading and the wizard's note no longer mark themselves ([Amendment 10](#amendment-10-2026-12--what-the-set-editor-says-a-set-is)). The summary is drawn apart and keeps its own mark.
- **The comparison moves with the editor, and is marked where it is drawn beside words not yet moved.** Those places are an edit's confirm step and a set's What changed ([Amendment 6](#amendment-6-2026-12--the-overviews-frame-a-part-smaller-than-a-view)). The folder's toggle the restore wizard shares with the editor's tree marks itself there too.
- **A field inside a label is a hole.** Each of the retention's six fields sits where its word puts it, so a language orders the number and its unit.
- **What the ticks select is counted:** the folders selected, the exclusions from the tree, and the rules. "2 pattern rules" replaces "2 pattern rule(s)", the only change to the English. A folder unticked with something kept inside it is a sentence of its own, one for each of a folder listed in full and one not yet.
- **An example a rule's form gives is the rules' spelling, in a hole:** "*.iso", "node_modules", "*.docx", "Projects/**" and "Projects" ([Amendment 4](#amendment-4-2026-12--the-diagnostics-view-and-the-configurations-spellings)).
- **A volume's line is a word with its folder, file system and mount point in holes.** One word is for a line saying what the folder would be given, and one for a line that does not. A kind of volume snapshot the page does not know goes in a word's hole as the service named it, and why a folder would be read live is the service's words.
- **A count in the comparison is a counted word for each kind of change.** So are the files not shown, and the files that could not be read. A count whose files only the backup can name is a word around it.

**What moved.** 129 words in 140 forms:
- twenty of the wizard's frame and steps;
- forty-seven of the parts' dialogs and the full walk;
- six of a destination's choice;
- twelve of the rules;
- nine of the tree;
- six of what the ticks select;
- four of what the service says;
- thirteen of the volumes;
- six of the comparison's own, and six kinds of change.

`Page.resx` holds 811.

**What holds it.**

- `Web.DomTests/SetEditorPseudoLocalisedDomTests` works through the editor in a browser asking for `qps-ploc`:
  - It opens each part of an existing set: a schedule every few hours, with its next runs, a defect and a warning, and walked in full in a form of its own; a folder tree with folders and files, one excluded, one that will not list, one empty, and a folder kept inside one unticked; the rules; a destination with an override; the retention's fields; and the other settings with what a volume snapshot would give each of five folders.
  - It opens a set with no schedule, no rule and no destination chosen.
  - It compares what a backup would capture, with names withheld, a count past its sample and a file unreadable.
  - It walks every step of the new-set wizard, comparing against no backup.
  - It reads the comparison where an edit is confirmed and where a set's changes are asked for.

  No word is cut short, and none is English the page wrote; the service's words, the names, the rules, the paths, the file systems and the dates are set aside. The editor is marked with the pseudo culture and nothing inside it marks itself; the comparison beside unmoved words is marked where it is drawn, and so is the restore wizard's folder toggle. A browser naming no language reads every part in English, a count of one in the singular, unmarked.
- `Web.DomTests/SetSummaryPseudoLocalisedDomTests` now holds a part's heading and the wizard's note to the editor's mark, and `Web.Tests/ConsoleAdminScriptTests` names the storage shape's word by its key.
- **The red** was the editor unmarked and in English, and the English twin stopping at its count of rules.
- **Sixty-five mutants put back a fault each**, and each failed a test:
  - the wizard, a part's dialog, the confirm step's comparison or its detail, What changed's lines or the restore wizard's toggle not marked;
  - in English, one each of:
    - the wizard: a step's name, its tick, its Next, the name step's lead and the filters' label;
    - a part's dialog: the comparison's button, its Save, the name's example, the schedule's choices' name, manual, a unit, the full walk's lead and its number's name;
    - the rules and the destinations: the rules' lead, a rule's placeholder and kind, the destinations' lead, a retention field's label, the shape's lead, the volume snapshot's tick, an override and its field, a filter's example, a rule's removal and no rule;
    - the tree and what the ticks select: a folder's toggle, a folder that will not list, a tick's name, the excluded mark, an empty folder, nothing selected, the folders selected, the rules counted and a folder kept inside;
    - what the service says: a defect's lead, the runs and a manual set's runs;
    - the volumes: a kind of snapshot, a kind not known, a volume's line and a volume not known;
    - the comparison: the walk, the baseline, never backed up, nothing else changed, the unreadable, a count's name, the names withheld and the more not shown;
  - an optional step said as required, hours said as days, a full walk of its own left unsaid, the weeks kept said as months, a filter's example said as an exclusion's, adding an exclusion said as a filter, collapse said as expand, a warning said as a defect, an outcome left unsaid, and a withheld count shown with names.
- **One first survived, and the test was tightened for it:** the note that the source is being walked, in English, passed because the service answered before it could be read. The test now holds a new set's comparison until it has read the note.

**What remains.** The set's save and its confirm step; the other dialogs (a destination's, a pairing's, an invite's, an archive's discovery and the passphrase before an adoption, and the restore wizard); the page title's frame; the gates; toasts; and the stale banner.

## Amendment 12 (2026-12) — a set's save, and the toasts and reports it raises

What a set's save says moves:
- the confirm step an edit to a set's folders or rules opens: what the edit changes, what it warns of, where the comparison stands, and its two buttons;
- the report of what the service did with a save, and the report of what changed under a set;
- every toast the set editor raises: a name missing or taken, no folder ticked, no destination chosen, an override, a retention or a priority that is not a whole number, a step not answered or not yet resolved, a set confirmed with no name or no folder, a set created or saved, and the editor's refusals (a save, a comparison, a draft's check and a folder's listing);
- what every toast and every report says of itself: a toast's Dismiss and the count of times it was said, a report's Close and its line when there is nothing to report.

**Decision.**

- **The confirm step is marked as one region**, so its comparison no longer marks itself ([Amendment 11](#amendment-11-2026-12--the-set-editor-said-whole)). A report whose heading and lead are said from the words is marked whole too: a saved set's report and What changed.
- **A toast said from the words is marked whole.** Its caller says so. A refusal's toast is then a word of its own, with the caller's lead and the service's message in holes; the service's words are as they came.
- **What every toast and report says of itself is said from the words for all of them.** In a toast or a report not yet moved it is marked where it is drawn: a toast's Dismiss and its count, a report's Close and its line when there is nothing to report. The heading, lead and lines stay its caller's English.
- **The files the rules stop capturing are counted.** "2 files the last backup holds will no longer be included — future backups skip them …" replaces "2 file(s) …", and one file is said in the singular. That is the only change to the English.
- **A step's name and a section's title go in a hole as the page says them:** "Step 2, Sources, still needs an answer"; "Change… under 'What is backed up'".

**What moved.** 40 words in 42 forms:
- thirteen of the confirm step;
- two of every report, three of a saved set's report and two of What changed;
- four of every toast and a refusal's frame;
- three of the editor's refusals, eleven of what it checks, and two of a set created or saved.

`Page.resx` holds 853.

**What holds it.**

- `Web.DomTests/SetSavePseudoLocalisedDomTests` works through a set's save in a browser asking for `qps-ploc`:
  - It confirms an edit to a set's folders and rules four ways: while the comparison runs, once it has run with files the rules stop capturing, once it could not run, and once the service answered it oddly.
  - It applies the edit and reads what the service did, and reads the same of a save that needed no confirm and of one the service said nothing of.
  - It asks what changed under a set, once while the comparison is refused.
  - It meets each toast the editor raises, a refusal with no lead of its own among them, and a toast said twice.
  - On the Maintenance view it reads a toast said twice and a report, neither yet moved: their Dismiss, count and Close are marked, and nothing else in them is.

  No word is cut short, and none is English the page wrote; the service's words, the names, the paths and the rules are set aside. The confirm step, the two reports and each toast the editor raises are marked with the pseudo culture, and nothing inside them marks itself. A browser naming no language reads the same parts in English, a count of one in the singular, unmarked.
- `Web.DomTests/SetEditorPseudoLocalisedDomTests` now holds the comparison to the confirm step's mark and the report's, and `Web.Tests/ConsoleAdminScriptTests` names a material save's word by its key.
- **The red** was the confirm step, the reports and the toasts in English and unmarked, and the English twin finding no report region and "2 file(s)".
- **Fifty-five mutants put back a fault each**, and each failed a test:
  - the confirm step, a moved report, a moved toast, a refusal's toast, a listing's refusal, the live comparison's refusal, the draft check's refusal, What changed or a saved set's report not marked;
  - a report not yet moved marked whole, or its Close left unmarked; a toast not yet moved leaving its Dismiss or its count unmarked; a moved report marking its Close again, or a moved toast its Dismiss;
  - in English, one each of:
    - every toast and report: the Dismiss, the count, the Close and the line when there is nothing to report;
    - the confirm step: its title, its lead, a folder added, the rules' counts, the folders changed, not compared, comparing, Back, Apply and an odd answer;
    - the reports: a saved set's title, What changed's title and its lead;
    - the refusals: a refusal with no lead of its own, the save's, the comparison's and the listing's;
    - what the editor checks: a name needed or taken, no folder, no destination, an override, a retention, a priority, a step not resolved or not answered, a set confirmed with no name or no folder, and a set saved;
  - a count of two said as one, files no longer included said of one, a material save said as a plain one and the reverse, and a set created said as saved and the reverse.
- **Five first survived, and the test was tightened for them:**
  - a moved toast marking its Dismiss again passed because a toast's own parts were not read for a mark; each toast is now held to carry none inside it;
  - a refusal said in English with no lead of its own, What changed's refusal in English, the line of a report with nothing in it, and the live comparison's refusal unmarked each passed because nothing reached them. The test now has the service refuse a live comparison, a draft check and What changed, and answer a save with nothing to say.

**What remains.** The other dialogs (a destination's, a pairing's, an invite's, an archive's discovery and the passphrase before an adoption, and the restore wizard); the other reports' headings and lines; the other toasts; the page title's frame; the gates; and the stale banner.

## Amendment 13 (2026-12) — a destination's dialog, and the folder picker

A destination's dialog moves:
- the dialog a destination of each kind is declared or changed in: a folder, a paired peer, a bucket and a container;
- what a bucket's and a container's fields say of the credential the service holds;
- each thing the dialog checks before it saves, its save's refusal and toast, and the report of what the service did with the save;
- the dialog that removes a destination, its refusal and its report;
- what a credential that was not stored is said as, each way it can fail;
- the folder picker, which a local destination's folder and a restore's target are chosen with.

**Decision.**

- **The dialog and the removal are each marked as one region**, and so are their reports and toasts ([Amendment 12](#amendment-12-2026-12--a-sets-save-and-the-toasts-and-reports-it-raises)).
- **A part shared with a place not yet moved takes the mark of where it is drawn.** The folder picker is drawn inside the destination's dialog and inside the restore wizard. Drawn inside a part already said from the words, it takes that part's mark; drawn anywhere else, it carries its own.
- **A toast that is wholly the console process's words is not said from the words.** When the console process says why it did not store a credential, its reason is the toast and the toast is not marked; only when it gives none is the page's own sentence said.
- **A kind of credential is a sentence of its own.** An access key, an account key and a shared access signature each have their own sentence for each way a store can fail, so a language can say each as its grammar needs.
- **A signature's day is a sentence for each case:** held with no day, honoured until a day, and past it.
- **The configuration's spellings and an example's spelling go in holes:** a failure domain's, an addressing's and a peer's role, a rate, a region, how an address begins, and an endpoint's example. A destination's, a peer's and a folder's name, a fingerprint and a day the service gives are as they came.

**What moved.** 86 words:
- thirty-six of the dialog;
- nine of a bucket's fields and fourteen of a container's;
- nine of the dialog's toasts and two of its reports;
- four of the removal;
- six of a credential not stored;
- six of the folder picker.

There is no change to the English. `Page.resx` holds 939.

**What holds it.**

- `Web.DomTests/DestinationDialogPseudoLocalisedDomTests` works through a destination's dialog in a browser asking for `qps-ploc`:
  - It opens the dialog to declare each kind of destination, and to change one of each kind: a bucket with its key held, and containers holding a signature until a day, past it or with no day, or the account key.
  - It browses for a folder, into one with none in it, past one it cannot read and to one that will not list.
  - It meets each thing the dialog checks, a save refused, a save the service has lines for and one it has none for, and a destination's removal refused and done.
  - It stores a credential, and meets each way one is not stored: the console process saying why, saying nothing, or not answering.
  - It opens the restore wizard's folder picker, which is not yet moved, and reads it marked there.

  No word is cut short, and none is English the page wrote; the service's and the console process's words, the names, the paths, the addresses and the configuration's spellings are set aside. The dialog, the removal, their reports and each toast they raise are marked with the pseudo culture, and nothing inside them marks itself, the picker included. A browser naming no language reads the same parts in English, unmarked.
- `Web.Tests/ConsoleServiceSettingsScriptTests` names a deep verify cadence's words by their keys.
- **The red** was the dialog without a region of its own and in English. Its English twin was read against today's page with the region added and nothing else, and it passed.
- **A hundred and thirteen mutants put back a fault each**, and all but one failed a test:
  - the dialog, the removal, either report, a check's toast, a save's toast, either refusal, a credential's toasts or the picker's refusal not marked; the console process's own reason marked; the picker marking itself inside the dialog, or never;
  - a local destination's blank said as never, its deep verify said as another kind's, another kind's drill said as a local one's, an ended signature said as honoured, a signature with no end said with one, a held key said as none, an account key or a signature said as an access key, the console process's reason dropped, a new destination's button said as a save, the removal's name not in bold, every failure domain said as derived, and a peer's role left unsaid;
  - each of the slice's eighty-six words put back in English, one at a time.
- **The survivor is equivalent:** a paired peer's choice put back in English. Its word holds only punctuation around its holes, so it reads the same in any language that keeps the holes in order.
- **One first survived, and the test was tightened for it:** a container's secret label in English passed because the folder the test could not read was also named "secret", and the reading set the word aside as a name. That folder is now named "attic".

**What remains.** The other dialogs (a pairing's, an invite's, an archive's discovery and the passphrase before an adoption, and the restore wizard); the other reports' headings and lines; the other toasts; the page title's frame; the gates; and the stale banner.

## Amendment 14 (2026-12) — the peers' dialogs, and a word typed to confirm

The peers' dialogs move:
- issuing an invite, the dialog that shows it once issued, copying its code, and revoking one;
- pairing with a remote service, and the dialog that shows the pairing made;
- ending a pairing;
- re-pointing a replica to another paired device;
- acknowledging a claim on a replica;
- each one's checks, refusals, toasts and reports.

**Decision.**

- **Each dialog is a region of its own, marked with the words' language**, and so are its reports and toasts ([Amendment 12](#amendment-12-2026-12--a-sets-save-and-the-toasts-and-reports-it-raises)).
- **A word a person types to confirm is a token the page checks, kept as the page spells it.** The label around it is a word, "Type {0} to confirm", and the token goes in its hole: a peer's name, "re-point" and "acknowledge". A token said from the words would be what the page checks too. That is left for when a language is added, so that a token and the label can be translated together.
- **A part said in bold within a sentence is a word of its own in a hole:** "your approval" and "once". The invite's roles are said without the bold their "to" and "to them" carried, so each role is one word.
- **A role, an address, an invite's code and id, a replica's id, a peer's name and fingerprint, a size and a date are as they came.** An example of an address keeps its spelling in holes. An example of a name ("anna's laptop", "the vault") is a word.

**What moved.** 72 words:
- five said in more than one dialog;
- twenty-seven of an invite: thirteen to issue it, eight once issued, six to revoke it;
- eighteen of pairing: thirteen to pair, five once paired;
- eight of ending a pairing, eight of re-pointing a replica and six of acknowledging a claim.

There is no change to the English text. `Page.resx` holds 1011.

**What holds it.**

- `Web.DomTests/PeerDialogsPseudoLocalisedDomTests` works through the peers' dialogs in a browser asking for `qps-ploc`:
  - It issues an invite, shown with the address to pair against and with the warning that stands in for one, copies its code, and is refused the clipboard.
  - It revokes an invite the page lists and one it does not.
  - It pairs with a remote service, granted a quota and none, and opens the destination's dialog from there.
  - It ends a pairing, re-points a replica to a device that stores here and where none does, and acknowledges a claim, from a row whose owner has a name and from one whose owner has none.
  - Each dialog is checked, refused and done.

  No word is cut short, and none is English the page wrote; the service's words, the codes, ids, names, fingerprints, addresses, roles, sizes, dates and the tokens typed to confirm are set aside. Each dialog, its reports and its toasts are marked with the pseudo culture, and nothing inside them marks itself. A browser naming no language reads every part in English, unmarked.
- `Web.Tests/ConsolePairingScriptTests` now reads the claim's warning from its word in `Page.resx`.
- **The red** was each dialog without a region of its own and in English. Its English twin was read against today's page with the regions added and nothing else, and it passed.
- **Ninety-six mutants put back a fault each**, and all but one failed a test:
  - each of the eight dialogs, each of the three reports, an invite's and a pairing's refusal, a check's toast or a copy's toast not marked;
  - a listed invite said by its id, a quota granted left unsaid, the role recorded left unsaid, the claimant left unsaid, no device to re-point to left unsaid, the word typed to re-point said otherwise, the address to pair against left unsaid, a copy said as refused, and a revoke done left unsaid;
  - each of the slice's seventy-two words put back in English, one at a time.
- **The survivor is equivalent:** a paired device's choice put back in English. Its word holds only punctuation around its holes, as Amendment 13's peer choice does.

**What remains.** The other dialogs (an archive's discovery and the passphrase before an adoption, the restore wizard, and the Maintenance view's confirmations); the other reports' headings and lines; the other toasts; the page title's frame; the gates; and the stale banner.

## Amendment 15 (2026-12) — the Maintenance view's confirmations, and what its actions answer

The confirmations the Maintenance and Snapshots views open move:
- applying retention;
- deleting a snapshot: the dialog while the service is asked, the dialog when it says the snapshot cannot go, and the confirmation;
- restarting the service.

So does what the Maintenance view's actions answer:
- a verification's toast, a check's toast and its findings, and a destination's verification;
- a sync's report, from the view and from a set's card on the Overview;
- a retention dry run's report, and the exported configuration;
- each action's refusal;
- what applying retention, deleting a snapshot and restarting say once done, refused or not answered.

**Decision.**

- **Each confirmation is a region of its own, marked with the words' language**, and so are its reports and toasts ([Amendment 12](#amendment-12-2026-12--a-sets-save-and-the-toasts-and-reports-it-raises)).
- **A toast wholly the console process's words is not marked** ([Amendment 13](#amendment-13-2026-12--a-destinations-dialog-and-the-folder-picker)). When the console process says why retention or a deletion was not applied, its reason is the toast. When it gives none, the page's own sentence is said.
- **The console process's reason beside the passphrase takes the dialog's mark**, as the service's words do in every region already moved. The advice on which passphrase to enter follows it in a word of its own, "{0} {1}", so a language may join the two its own way. A verification's toast and its sentence on sealed records are joined the same way.
- **A count says each form.** A verification's blobs, failures and sealed records were said as "blob(s)", "failure(s)" and "record(s)". Each is now a word with a form for each count, so the English text changes: "Verified 3 blobs at digest — 0 failures."
- **A depth is said as the command line spells it**, as the view's choice of depth says it ([Amendment 5](#amendment-5-2026-12--the-maintenance-view-and-the-receipts-words)).
- **The words typed to confirm stay the tokens the page checks** ([Amendment 14](#amendment-14-2026-12--the-peers-dialogs-and-a-word-typed-to-confirm)): "apply", "delete" and "restart", each in the label's hole. The label is a word of the confirmations' own.
- **A snapshot is named by its date, as the browser formats it, and its set's name in bold**, or by its set alone when the page does not list it.

**What moved.** 55 words in 59 forms:
- six said in more than one confirmation;
- twenty-one of what the Maintenance view's actions answer, four of them counts;
- seven of applying retention;
- sixteen of deleting a snapshot;
- five of restarting the service.

`Page.resx` holds 1070.

**What holds it.**

- `Web.DomTests/MaintenanceActionsPseudoLocalisedDomTests` works through the actions and confirmations in a browser asking for `qps-ploc`:
  - It verifies, clean, with failures and with sealed records.
  - It checks, clean and with findings, and verifies a destination, clean and damaged.
  - It syncs from the view and from a set's card, runs retention dry, and views the configuration.
  - It applies retention: without a passphrase, with the wrong one, and refused with a reason and without. It does so with the console process not answering, refusing in its words and refusing in none, and then applied.
  - It deletes a snapshot:
    - asked while the service answers, refused, answered unexpectedly, and with nothing to report;
    - of a set the page does not list;
    - with each refusal of the passphrase and each answer of the console process;
    - then deleted, and pending on two copies and on none.
  - It restarts the service.
  - Each action is refused once.

  No word is cut short, and none is English the page wrote. Set aside: the service's and the console process's words; a set's, a snapshot's and a destination's name; a depth as the command line spells it; the configuration's spellings; a date; and the words typed to confirm. Each confirmation, each report and each toast said from the words is marked with the pseudo culture, and nothing inside them marks itself. A toast wholly the console process's words marks only its Dismiss. Each toast said from the words, and each line the page says beside a passphrase, is one word whole. A browser naming no language reads every part in English, unmarked.
- `Web.DomTests/ConsoleViewsDomTests` reads a verification's toast in its new English.
- `Web.DomTests/SetSavePseudoLocalisedDomTests` reads a toast and a report not yet moved in a destination's drill. It used to read them in the exported configuration, which this amendment moves.
- **The red** was each confirmation without a region of its own and in English. Its English twin was read against today's page with the regions added and nothing else. It passed everywhere but at the verification's two toasts, whose counts it reads in their new forms.
- **A hundred and ten mutants put back a fault each**, and every one failed a test:
  - each of the five dialogs, each of the eight reports, each of the eight refusals, a verification's or a clean check's toast, either empty passphrase's, either unanswered console's or either unsaid refusal's toast, or the restart's toast not marked; either console reason marked, or dropped;
  - sealed records left unsaid, a verification's depth said otherwise, failures counted as blobs, retention's advice dropped or given to every refusal, a deletion's advice naming no set or always naming one, a snapshot's date left unsaid, its set not in bold, the copies waited on left unsaid or joined otherwise, an empty preview left blank, each word typed to confirm said otherwise or not in bold, a refusal's Close said as Cancel, a clean destination said damaged, a clean check reported, a pending deletion said done, retention's report left without its lines, and the configuration's line left unsaid;
  - each of the slice's fifty-five words put back in English, one at a time, a count as its other form.
- **Two first survived, and the test was tightened for them:** the words that join a reason to the advice after it, and a verification's toast to its sentence on sealed records, put back in English. Each holds only a space between its holes, so the English joined the two words outside any word. The test now holds each toast said from the words, and each line it says beside a passphrase, to one word whole.

**What remains.**
- The other dialogs: an archive's discovery and the passphrase before an adoption, the restore wizard, and letting a restore go.
- The other reports' headings and lines: a drill's, and a job's changes and failures.
- The other toasts: a backup queued, a job's cancellation, a log level changed and a diagnostic bundle saved.
- The page's own sentences when the console process does not answer a command.
- The page title's frame, the gates and the stale banner.

## Amendment 16 (2026-12) — a job's dialog, its reports, and the passphrase gate

These move:
- the dialog that shows one run of a backup, and the run's report in it;
- what a run changed, and what it could not capture, with their refusals;
- the passphrase gate before each look at a backup's files: browsing a snapshot, comparing with the last backup, reading what a kept restore did not restore, a run's changes and failures, and a notice's files.

**Decision.**

- **The dialog and the gate are each a region of their own, marked with the words' language**, and so are the reports and toasts they raise ([Amendment 12](#amendment-12-2026-12--a-sets-save-and-the-toasts-and-reports-it-raises)). The gate's region is `passphrase-gate`, as the page's own token gate holds the name `gate`.
- **The gate says why it asks with a word for each look**, in the hole of the line under its heading.
- **When the console process says no reason, each place that asked says so in its own words.** The gate's request no longer words what it did not hear: it tells whoever asked that the console process did not answer, or refused and gave no reason. The gate says each in its words. The restore wizard, which asks the same way, keeps its English until it moves.
- **A capture failure's reason is the service's name for it**, as the command line prints it ([ADR-0031 Amendment 86](0031-exception-messages-are-resources.md#amendment-86-2026-12--what-a-jobs-report-its-changes-and-its-failures-say-is-resources)).
- **A run's counts say each form, and the time it took is said by the span words.** "file(s)" and "failure(s)" become counted words, and "2.0h", "5m" and "10s" read "2.0 h", "5 min" and "10 s", so the English changes.

**What moved.** 57 words in 69 forms:
- twenty-one of the gate, six of them the looks it stands before;
- five of the dialog;
- fourteen of the run's report, five of them counts;
- ten of what a run changed, five of them counts;
- seven of what a run could not capture, two of them counts.

`Page.resx` holds 1139.

**What holds it.**

- `Web.DomTests/JobDialogPseudoLocalisedDomTests` works through a job's dialog in a browser asking for `qps-ploc`:
  - It opens five runs: one that kept a record, its partial snapshot listed here; one whose snapshot is whole; one whose snapshot is not listed and whose record predates the run record; one that committed no snapshot; and one from before the run record that kept a detail.
  - It reads what a run changed: against the previous backup with samples cut short, with nothing else changed, and for a set's first backup.
  - It reads what a run could not capture: more than the report shows, and nothing.
  - It meets the gate before each look that asks for it. The gate is refused when left empty and with the wrong passphrase. The console process cannot check the passphrase, in its words and in none, does not answer, and refuses in its words and in none. The backup refuses to open, and opens to an answer the page does not know. A set is not configured here.
  - Each look is refused once.

  No word is cut short, and none is English the page wrote. Set aside: the service's and the console process's words, a set's name, a path, a snapshot's id, a capture failure's reason, a size and a date. The dialog, the gate, each report and each toast said from the words are marked with the pseudo culture, and nothing inside them marks itself. Each toast said from the words, each line the gate says, each run's heading and each reason a failure is given is one word whole. A browser naming no language reads every part in English, unmarked.
- `Web.Tests/ConsoleJobsScriptTests` now holds what a run changed to the word that says how much of a sample it leaves out, where it held it to the English.
- **The red** was the dialog and the gate without a region of their own and in English. Its English twin was read against today's page with the regions added and the counts and spans in today's spellings, and it passed.
- **Ninety mutants put back a fault each**, and every one failed a test:
  - the dialog, the gate, either report, either report's refusal, the backup's refusal to open, the gate's empty passphrase or a set not configured not marked;
  - hours or seconds said as minutes, the files planned left unsaid, no file unreadable said as some, a run's own detail dropped, a partial capture said complete, a snapshot not listed said as none, the copies' lines dropped, nothing else changed said always, a first backup said compared, a sample's or the failures' rest left unsaid, nothing failed left unsaid, a failure's reason dropped, the gate's set not in bold, a run's changes asked for as its failures;
  - the console process's reason dropped, no answer said as a refusal, an unsaid refusal said as nothing or not told, no answer not told, the backup's reason dropped, and the dialog's Close or the gate's Unlock said as Cancel;
  - each of the slice's fifty-seven words put back in English, one at a time, a count as its other form.
- **Two first survived, and the test was tightened for them:**
  - The run's heading put back in English survived, since its word holds only a dash between its holes. The test now holds each run's heading to one word whole.
  - "complete capture" put back in English survived, since no run in the walk had a whole snapshot listed. The walk now opens one.

**What remains.**
- The other dialogs: an archive's discovery and the passphrase before an adoption, the restore wizard, letting a restore go, and a full backup's confirmation.
- The other reports: a drill's, what a kept restore did not restore, a notice's files, and what retiring staging, upgrading a format, removing or adopting a set, provisioning write-only and setting up say.
- The other toasts: a backup queued, a job's cancellation, a log level changed, a diagnostic bundle saved and a restore let go.
- The page's own sentences when the console process does not answer a command.
- The page title's frame, the token gate and setup, and the stale banner.

## Amendment 17 (2026-12) — what the views' other actions answer

These move:
- a set's backup, full walk and full backup, with the full backup's confirmation;
- a job's cancellation;
- a destination's restore drill, and its report;
- a log level set and a diagnostic bundle saved from the Diagnostics view;
- a notice's files, and acknowledging one notice or every notice;
- retiring a set's staging archive and upgrading its format, each with its confirmation and its report.

**Decision.**

- **The three confirmations are each a region of their own, marked with the words' language**, and so are the reports and toasts the actions raise ([Amendment 12](#amendment-12-2026-12--a-sets-save-and-the-toasts-and-reports-it-raises)). The line the service answers a log level with is its own, so that toast marks only its Dismiss.
- **The word a person types to confirm is kept as the page checks it** ([Amendment 14](#amendment-14-2026-12--the-peers-dialogs-and-a-word-typed-to-confirm)), in the hole of the label the confirmations share ([Amendment 15](#amendment-15-2026-12--the-maintenance-views-confirmations-and-what-its-actions-answer)).
- **A sentence that names another part of the page says it in that part's word.** The full backup's confirmation names the set card's button that looks in every folder, and a cancellation names the state the job will settle in, each as the page says it where it is drawn.
- **A diagnostic bundle's counts say each form.** "log record(s)" becomes a counted word, so the English changes: "3 log records", "1 log record". How many older records were left out is a counted word of its own, and the toast is one sentence for each way the bundle was saved.
- **The set editor's save keeps an example of what has not moved.** The drill it used is moved, so `Web.DomTests/SetSavePseudoLocalisedDomTests` now asks for a set's removal instead.

**What moved.** 36 words in 38 forms:
- four of a set's backup buttons;
- three of the full backup's confirmation;
- two of a job's cancellation;
- four of a drill;
- eight of the Diagnostics view's actions, two of them counts;
- five of a notice's actions;
- five of retiring staging, and five of upgrading a format.

`Page.resx` holds 1177.

**What holds it.**

- `Web.DomTests/ViewActionsPseudoLocalisedDomTests` works through the views' other actions in a browser asking for `qps-ploc`:
  - It starts a backup, a full walk, and a full backup from its confirmation.
  - It cancels a job.
  - It drills a destination that restored, and one that could not.
  - It sets a log level, and saves a diagnostic bundle with paths and without, with older records left out and with none.
  - It shows a notice's files behind the passphrase gate, and acknowledges one notice and every notice.
  - It retires a set's staging archive and upgrades its format, each from its confirmation, and each asked for a set no longer configured.
  - Each action is refused once.

  No word is cut short, and none is English the page wrote. Set aside: the service's words, a set's and a destination's name, a job's id, a file's path and each word a person types to confirm. Each confirmation, each report and each toast said from the words is marked with the pseudo culture, and nothing inside them marks itself; a toast wholly the service's words marks only its Dismiss. Each toast said from the words is one word whole. A browser naming no language reads every part in English, unmarked.
- `Web.Tests/ConsoleFormatUpgradeScriptTests` reads what upgrading costs from the word the confirmation says.
- **The red** was the views' other actions answering in English, their confirmations without a region of their own. Its English twin was read against today's page with the regions added, and it differed only in the bundle's count.
- **Seventy-four mutants put back a fault each**, and every one failed a test:
  - any of the three confirmations, a backup's, a full walk's or a full backup's refusal or toast, a cancellation's refusal or toast, a drill's refusal or report, a level's or a bundle's refusal, a bundle saved, a notice's files refused or shown, either acknowledgement's refusal, a set gone from either confirmation, or either confirmation's refusal or report not marked;
  - the service's level line marked as the page's;
  - a drill that could not restore said restored, a bundle with paths said without and one without said with, none left out said as some, the records counted as those left out, the walk's button named as the full backup's, the state a cancel settles in said as another, the word to type for either confirmation not in bold, a retirement's set named by its id, and a full walk queued said as a backup;
  - each of the slice's thirty-six words put back in English, one at a time, a count as its other form.
- **Two first survived, and the test was tightened for them.** A bundle with older records left out and no paths, and one with paths and none left out, each put back in English, survived: the walk saved a bundle only the other two ways. It now saves one each way.

**What remains.**
- The other dialogs: an archive's discovery and the passphrase before an adoption, the restore wizard, and letting a restore go.
- The other reports: what a kept restore did not restore, and what removing or adopting a set, provisioning write-only and setting up say.
- The other toasts: a restore let go, and a set's removal refused.
- The page's own sentences when the console process does not answer a command.
- The page title's frame, the token gate and setup, and the stale banner.

## Amendment 18 (2026-12) — letting a restore or a receipt go, and what a kept restore did not restore

These move:
- the dialog that lets one restore left unfinished go, and the one that lets every one go, with its list to untick and its days;
- the dialog that lets one restore receipt go, and the one that lets every one go, with the same;
- what letting go says: the toasts, and the dialog that names those the service would not let go and those that stay;
- the report of what a kept restore did not restore, behind the passphrase gate.

**Decision.**

- **Each dialog, and what letting go says, is a region of its own, marked with the words' language**, and so are the reports and toasts the actions raise ([Amendment 12](#amendment-12-2026-12--a-sets-save-and-the-toasts-and-reports-it-raises)). An ok toast a command raises is marked when its refusal is.
- **What stays is said one sentence per reason, joined by a word.** The sentence for those too young to go is the caller's, since a run begins and a receipt's run ends, and the days it names are a counted word. How many went, of how many were asked, and how many the person unticked are counted words too.
- **A run's name, a set's name and why the service would not let one go are as they came**, in the hole of a word that says each one beside its reason.
- **A file's outcome in what a kept restore did not restore is a word of its own**: failed, skipped or degraded. An outcome the page has no word for is said as the service sent it.

**What moved.** 56 words in 65 forms:
- twenty-two shared by the dialogs and what letting go says, four of them counts;
- twelve of letting a restore left unfinished go, two of them counts;
- thirteen of letting a receipt go, two of them counts;
- nine of what a kept restore did not restore, one of them a count.

`Page.resx` holds 1242.

**What holds it.**

- `Web.DomTests/LettingGoPseudoLocalisedDomTests` works through letting go in a browser asking for `qps-ploc`:
  - It lets one restore left unfinished go, listed and not, refused and let go.
  - It lets every one go: with the days refused, the listing refused, one the service will not let go and one unticked, by age with some staying, with none old enough, and with none left.
  - It lets one receipt go, refused and let go.
  - It lets every receipt go: with some not shown and with all shown, with the days refused, the listing refused, one the service will not let go, and by age with one that does not say when its run ended.
  - It reads what a kept restore did not restore, refused and read, one file's outcome never heard of among them.

  No word is cut short, and none is English the page wrote. Set aside: the service's words, a run's and a set's name, a folder, a file's path and an outcome the page does not know. Each dialog, each report and each toast said from the words is marked with the pseudo culture, and nothing inside them marks itself. Each toast said from the words is one word whole. A browser naming no language reads every part in English, unmarked.
- **The red** was letting go answering in English, its dialogs without a region of their own. Its English twin was read against today's page with the regions added, and it passed.
- **Ninety-two mutants put back a fault each**, and every one failed a test:
  - any of the five dialogs, an ok toast from the words, one run's or one receipt's answers, either listing's refusal, either days refused, nothing left, what went, a receipt's refusal or what a kept restore did not restore not marked;
  - what stays dropped from what went or from a refusal's lead, those refused counted as gone, those unticked left unsaid beside the young, the days miscounted, a run's set dropped from its label, an unreadable receipt dated, every receipt shown said as some not, a listed run said as not listed, an outcome never heard of or a skipped file said as failed, a file's reason dropped, the files not shown or the folder restored to left unsaid, why an undated receipt stays dropped, the name of one not let go dropped, runs begun lately said as receipts ended, nothing gone said as some, some staying headed as some refused, and the days' label said of receipts for runs;
  - each of the slice's fifty-six words put back in English, one at a time, a count as its other form.
- **Four first survived, and the test was tightened for them.** Which run is let go, one named with why, and a file's line with and without its reason, each put back in English, survived: each word holds only punctuation between its holes. The test now holds each heading, line, name listed and line of a report to one word whole.

**What remains.**
- The other dialogs: an archive's discovery and the passphrase before an adoption, and the restore wizard.
- The other reports and toasts: what removing or adopting a set, provisioning write-only and setting up say.
- The page's own sentences when the console process does not answer a command.
- The page title's frame, the token gate and setup, and the stale banner.

## Amendment 19 (2026-12) — making a set write-only, finding a destination's backups, and adopting one

These move:
- the ceremony that makes a set write-only, and what it answers;
- the dialog that lists the backups a destination holds, and its refusal;
- the dialog that asks for the passphrase before an archive's adoption, what the adoption answers before and after its preview ([Amendment 10](#amendment-10-2026-12--what-the-set-editor-says-a-set-is)), and its report.

**Decision.**

- **Each dialog is a region of its own, marked with the words' language**, and so are the reports and toasts the ceremonies raise ([Amendment 12](#amendment-12-2026-12--a-sets-save-and-the-toasts-and-reports-it-raises)).
- **The two ceremonies that set a passphrase for good share their warning**, the box that acknowledges the loss, and the page's sentence when the console process refuses and gives no reason. Their passphrase field, Cancel, and the sentences for an empty passphrase and a console process that does not answer are the confirmations' ([Amendment 15](#amendment-15-2026-12--the-maintenance-views-confirmations-and-what-its-actions-answer)), whose comments now say they are any confirmation's.
- **A refusal in the console process's words is its own, and marks only its Dismiss**; the page's sentence where it gives none is said from the words, marked. One helper says it, for both ceremonies, at every step.
- **What the bold words say is a word of its own**, in the hole of the sentence it stands in: what losing the passphrase costs, and what a write-only service can never do.
- **An archive's snapshots are counted as the browser counts**, so a count past a thousand reads with the browser's grouping.

**What moved.** 33 words:
- four shared by the two ceremonies;
- six of making a set write-only;
- fourteen of the dialog that lists a destination's backups;
- seven of the passphrase before an adoption;
- two of an adoption's report.

`Page.resx` holds 1275.

**What holds it.**

- `Web.DomTests/CeremoniesPseudoLocalisedDomTests` works through the ceremonies in a browser asking for `qps-ploc`, the console process's answers routed through the page:
  - It makes a set write-only: without a passphrase, without the acknowledgement, with the console process not answering, refusing in its words and in none, answering in its words and in none, and provisioned.
  - It finds a destination's backups: refused, with none, and with one a set owns, one this installation wrote and one nobody has yet.
  - It adopts one: without a passphrase, without the acknowledgement, with each of the console process's answers, with a folder left without a path, refused at the confirmation in its words and in none, and adopted with a folder not found here.

  No word is cut short, and none is English the page wrote. Set aside: the service's and the console process's words, a set's and a destination's name, an archive's identity, a folder, what wrote an archive and a date. Each dialog, each report and each toast said from the words is marked with the pseudo culture, and nothing inside them marks itself; a toast wholly the console process's words marks only its Dismiss. Each toast said from the words, and each heading and line under it, is one word whole. A browser naming no language reads every part in English, unmarked.
- **The red** was the ceremonies answering in English, their dialogs without a region of their own. Its English twin was read against today's page with the regions added, and it passed.
- **Sixty-three mutants put back a fault each**, and every one failed a test:
  - any of the three dialogs, either ceremony's empty passphrase, acknowledgement or console process not answering, an unsaid refusal, the write-only report, discovery's refusal, a folder without a path, or the adoption's report not marked;
  - the console process's words marked as the page's, its reason dropped, write-only's or adoption's refusal message or detail dropped at either step, an owned archive or this installation's said as nobody's, an owned archive offered for adoption, the folders not found left unsaid, an archive's snapshots miscounted, what losing the passphrase costs or what the service can never do not in bold, the archive's identity dropped from the ask, and the set name's hint dropped;
  - each of the slice's thirty-three words put back in English, one at a time.

**What remains.**
- The restore wizard, and the checks a kept plan and a resume make before it opens.
- The service settings' save: its refusal and the width of its pool.
- What removing a set and setting up say.
- The page's own sentence when the service cannot be reached.
- The page title's frame, the token gate and setup, and the stale banner.

## Amendment 20 (2026-12) — what the page says when nothing answers, its title, and the service settings' save

These move:
- the banner the page shows while no service answers, before any has answered and after one stopped;
- the page's title, which names the screen on show and the machine whose service answers;
- the page's own sentences when a command gets no answer: the console process not answering, the service not listening, and the console process failing without a reason;
- what the service settings' save answers.

**Decision.**

- **The banner is a region of the shell, marked with the words' language** as the bar is, and the toasts are marked as [Amendment 12](#amendment-12-2026-12--a-sets-save-and-the-toasts-and-reports-it-raises) has them.
- **The title is said from the words, around the screen's name and the machine's.** A title carries no language of its own, so it is said in the words' language unmarked. "FallbackPlan" alone, with no screen to name, is the product's name and no word.
- **A failed command's message says whose words it is.** A message the console process gives is its own: shown alone it marks only its Dismiss, and inside the page's sentence for a service that cannot be reached it fills the hole. Where the console process gives none, the page's own sentence is said. Only a message shown alone needs to say which it is, since one the service cannot be reached by is always said inside the page's sentence.
- **The command that starts the service is spelled as the command line spells it**, in the hole of the banner's sentence.
- **What the service says changed is its own**; where it says nothing, the page says the settings were saved.

**What moved.** 11 words:
- two of the banner;
- two of the title;
- four of a command that gets no answer;
- three of the service settings' save.

`Page.resx` holds 1286.

**What holds it.**

- `Web.DomTests/ConnectionPseudoLocalisedDomTests` works through what the page says when nothing answers, in a browser asking for `qps-ploc`, the console process's answers routed through the page:
  - the banner before any service has answered, and after one stopped answering;
  - the page's title on a view, with the machine whose service answers and before it has;
  - a command the console process drops, that it answers the service is not listening in its words and in none, and that it fails in its words and in none;
  - the service settings saved with the pool's width not a number, refused, said back by the service, and saved with nothing said.

  No word is cut short, and none is English the page wrote. Set aside: the service's and the console process's words, a machine's name, a command as the command line spells it, and a status code. The banner and each toast said from the words are marked with the pseudo culture, and nothing inside them marks itself; a toast wholly another's words marks only its Dismiss. The banner, each title and each toast said from the words is one word whole. A browser naming no language reads every part in English, unmarked.
- **The red** was the banner and the title in English, and the banner unmarked. Its English twin was read against today's page, and it passed.
- **Twenty-seven mutants put back a fault each**, and every one failed a test:
  - the banner, an unreachable service's toast, the page's transport sentence, the pool's width, the settings' refusal or settings saved not marked;
  - the console process's transport words or the service's settings lines marked as the page's;
  - the console process's reason dropped when the service is not listening or when it fails, a console process not answering said as a service not listening, the status code, the last contact, the command that starts the service, the machine in the title or the service's settings lines dropped;
  - each of the slice's eleven words put back in English, one at a time.

**What remains.**
- The restore wizard, and the checks a kept plan and a resume make before it opens.
- What removing a set and setting up say.
- The token gate and setup.

## Amendment 21 (2026-12) — the page that asks for its key, the sign-in screen and the setup ceremony

These move:
- the page that asks for its key, shown when the console is opened without the address that carries it;
- the sign-in screen, for the first account and after it;
- the setup ceremony's three steps: what it states before a passphrase is asked for, the passphrase with its meter, and the first account, with the toasts each raises and the report it ends with.

**Decision.**

- **Each gate is a region of the page, marked with the words' language** as the bar is. A line inside one that is the service's or the console process's is said there as it came, as a report's lines are ([Amendment 12](#amendment-12-2026-12--a-sets-save-and-the-toasts-and-reports-it-raises)).
- **The page that asks for its key is said before anything else is drawn.** It is shown without the boot that draws the views, so the markup's words are said first, for it and for the views alike.
- **A sentence that names a command keeps the command as the command line spells it, set apart as code**, in the sentence's hole. The markup names the word and the command, and the page sets the command in.
- **A failed command's message says whose words it is wherever it is shown alone.** The page's own sentences are marked so: a console process that does not answer, a service that is not listening, a refused key, and a failure without a reason. The console process's own messages are not. [Amendment 20](#amendment-20-2026-12--what-the-page-says-when-nothing-answers-its-title-and-the-service-settings-save) marked only the last, since the others were said only inside the page's sentence for a service that cannot be reached; the account step shows each of them alone.
- **The meter's bands are words, and so is the account step's button in each of its states.** The button is drawn bare and given its state and its words where the step's checklist is patched, which ends every drawing of the step, so it says it is creating the account while it does.
- **What the console process or the service says is its own**: the meter's findings, why the passphrase was not set, and why the account was not created. Where it says nothing, the page's own sentence is said.
- The meter's toast names the button that stays off by that button's word. It used to name a Continue button the step no longer has.

**What moved.** 55 words:
- three of the page that asks for its key, and one for the key refused;
- nine of the sign-in screen;
- forty-two of the setup ceremony: its steps, its facts and its advice, the passphrase's fields and meter, the account step, its toasts and its report.

Two words already said elsewhere are said here as well: the acknowledgement the ceremonies share, and the label of a passphrase's field. `Page.resx` holds 1341.

**What holds it.**

- `Web.DomTests/GatesPseudoLocalisedDomTests` works through the gates, in a browser asking for `qps-ploc`, the console process's answers routed through the page:
  - the console opened without its key;
  - the first account's screen, with the account refused, the sign-in refused in the service's words and answered in none, the console process dropping it, and the screen held while the service answers;
  - the sign-in screen;
  - setup's three steps, the meter answering each band and not answering at all, and a confirmation that does not match;
  - the passphrase refused by the console process in its words and in none, dropped, and held;
  - on the account step, a password the console finds wanting, one that is the passphrase, and a confirmation that does not match; then the account refused by the service in its words and in none, the console process dropping it, answering the service is not listening in its words and in none, failing in its words and in none, and refusing the page's key; and the step held;
  - setup ended with an account to create, and with none.

  No word is cut short, and none is English the page wrote. Set aside: the service's and the console process's words, the console's command and what it prints, and a status code. Each gate, each report and each toast said from the words is marked with the pseudo culture, and nothing inside them marks itself; a toast wholly another's words marks only its Dismiss. Each heading, line, label, button, title and toast said from the words is one word whole. A browser naming no language reads every part in English, unmarked.
- `Web.Tests/ConsolePageWordsTests` holds each gate marked in the markup and writing no words of its own, and reads the words a sentence holding a command names.
- **The red** was the gates in English and unmarked. Its English twin was read against today's page, and passed as far as the account step's button, which said nothing of creating the account while it did.
- **Eighty-six mutants put back a fault each**, and every one failed a test, one of them only after the test held each word in bold to one word whole:
  - any of the three gates, the key refused, a console process not answering, a service not listening, the meter's silence, the passphrase dropped, setup not completing, an account not created, or either of setup's reports not marked;
  - the console process's or the service's words marked as the page's, or passed over for the page's sentence;
  - the console's command dropped, a sentence holding a command said without its hole or with the command not set apart as code, the gate's words said only at boot, the gate's heading writing words of its own, the owner, the master key or the loss not in bold, the band dropped, an accepted passphrase said refused, the meter's toast naming no button, and the account step's button left bare;
  - working, setting and creating never said;
  - each word put back in English, one at a time.

**What remains.**
- The restore wizard, and the checks a kept plan and a resume make before it opens.
- What removing a set says.

## Amendment 22 (2026-12) — the restore wizard's first five steps

These move:
- the wizard's heading, its row of steps and the buttons that move between them;
- its first step, which checks the passphrase;
- its second, which chooses the copy to restore from, with the checks a kept plan and a resume make of that copy;
- its third, which chooses the backup by its date;
- its fourth, which ticks the files to restore;
- its fifth, which chooses where they land;
- the toasts each of them raises, the refusal of a plan among them.

**Decision.**

- **The wizard is a region, marked with the words' language on each of these steps.** On its last step, the review, which writes its own English until it moves, the wizard is not marked, and its heading and its row of steps are marked where they stand, as a part smaller than a view is ([Amendment 6](#amendment-6-2026-12--the-overviews-frame-a-part-smaller-than-a-view)).
- **The folder picker and a folder's toggle take the wizard's mark**, as a picker takes the mark of the dialog it is drawn in ([Amendment 13](#amendment-13-2026-12--a-destinations-dialog-and-the-folder-picker)); until now each marked itself there.
- **A count is said in each plural form.** The backup a date resolves to says how many files it holds, and what is ticked says how many selections it makes, where each said "files" and "selection(s)" whatever the count.
- **What the console process and the service say is their own**: why the passphrase could not be checked, why a source would not open, the notes the service makes of a copy, and why a plan was refused.
- **The name a copy is written under, beside a file already there, keeps the word the service writes into it**, and says so to the translator.
- The line that named the days a copy holds backups of had a word for none; a copy with no backups goes no further than its own step, so it is gone.

**What moved.** 80 words in 84 forms:
- thirteen of the wizard's frame;
- nine of its first step;
- four of the toasts its first step's answer raises;
- twenty of its second;
- eight of its third;
- thirteen of its fourth;
- thirteen of its fifth.

`Page.resx` holds 1425.

**What holds it.**

- `Web.DomTests/RestoreStepsPseudoLocalisedDomTests` works through the five steps, in a browser asking for `qps-ploc`, the console process's answers routed through the page:
  - the passphrase empty and wrong, and the console process dropping its check, failing it in its words and in none, and answering without a verdict;
  - no set configured;
  - a source among a replica on a path, in a bucket, in a container and at a peer, unopened by the passphrase, refused in the service's words, answered with no source, holding no backups, and this machine's records for a set that ships directly;
  - the date of a partial capture, a date before every backup and a whole one, with the source's notes;
  - the files loading, a folder with nothing in it, none, one and more than six ticked, and the backup proven at a destination chosen instead;
  - where they land, with and without the set's own folders, no folder given, and a plan the service refuses;
  - a kept plan whose set is not configured and whose source does not hold its backup, and a resume whose set is not configured, named and not, and whose source does not hold its backup.

  No word is cut short, and none is English the page wrote. Set aside: the service's and the console process's words, and a set's, a destination's and a file's name, a path, a store's address, a backup's identity, a date and a time. The wizard is marked with the pseudo culture on these steps and nothing inside it marks itself; on the review only its heading and its steps are. Each heading, line, label, button and toast said from the words is one word whole. A browser naming no language reads every part in English, unmarked.
- `Web.DomTests/DestinationDialogPseudoLocalisedDomTests` and `Web.DomTests/SetEditorPseudoLocalisedDomTests` hold the wizard's folder picker and toggle to the wizard's mark.
- **The red** was the steps in English and unmarked. Their English twin was read against today's page, and passed save for the two counts, which today's page says in one form.
- **A hundred and thirteen mutants put back a fault each**, and every one failed a test, three of them only after the tests held each step in the row to one word whole, held the source's values set apart as code, and read a link's sign beside a link not named for the word:
  - the wizard not marked on these steps, or marked whole on the review; its heading and steps unmarked there, or marked twice; the folder's toggle marked inside the wizard;
  - an empty passphrase, no set, a kept plan's or a resume's set gone, a refused source, nothing ticked, no folder or a refused plan raising a toast unmarked;
  - the console process's words passed over for the page's, a check's or a refused source's reason dropped, and the source's notes dropped;
  - a step's number, the resumed set's name, the days, the backup's time, the earliest, the proven backup's destination, how many more, the copy's date, the folder hint's date or the set's folders dropped;
  - a path's replica without its path, a container's with its holes swapped, a value not set apart as code, and this console process not in bold;
  - a set that stages said to hold this machine's records, a partial backup said whole, more than six said as six, open source said as next, an unopened set unnamed, and a tick box named without its file;
  - each word put back in English, one at a time.

**What remains.**
- The restore wizard's review: its plan, its run and its result.
- What a kept plan and a resume say before the wizard opens, and what a resume's plan says.
- The snapshot browser, which earlier amendments left out of what remains.
- What removing a set says.

## Amendment 23 (2026-12) — the restore wizard's review, its plan, its run and its result

These move:
- the review of a restore about to be planned and run, and what its plan says;
- the result of a run, and the resume it offers;
- the review of a kept plan, held to one made now;
- the review of a resume of a restore left unfinished;
- the toasts the review's actions raise.

What its plan says covers:
- the room each volume needs;
- the files and folders a target would open wider;
- what is missing, archived, or restored as an earlier version;
- what the set's other copies serve;
- a backup not proven where it is read.

The toasts are the plan's keeping, the run's and the resume's refusals, and the sentences a kept plan falls back on. Choosing a kept plan's file shares those sentences, so they move for it too.

**Decision.**

- **The wizard is marked with the words' language on every step**, and nothing inside it marks itself. On the review its heading and its row of steps no longer mark themselves where they stand ([Amendment 22](#amendment-22-2026-12--the-restore-wizards-first-five-steps)).
- **A count is said in each plural form**, where each said "file(s)", "object(s)", "blob(s)", "folder(s)" or "conflict(s)" whatever the count. That covers:
  - what a plan says is missing, archived, restored as an earlier version or opened wider;
  - what a run read around, found in place, resumed within and restored as an earlier version;
  - the blobs the set's other copies serve;
  - what a kept plan holds.

  The sentence on what a target would open wider agrees with all it names, files and folders alike.
- **The service's tokens are said in words**:
  - **A run's outcome** is said as complete, failed, cancelled or partial. One a newer service names, which this page has no word for, is said as it came.
  - **This machine's own archive** is said as "this machine's staging archive". The review used to name it by the service's token: "metadata store", or "staging" from an older service.
- **What the console process and the service say is their own.** That covers:
  - why a kept plan could not be made again, and what has changed since it was kept;
  - why a plan was refused, or not kept as a file;
  - the service's notes on a plan;
  - the files a plan or a run names.

  A toast wholly the console process's words is unmarked, as a toast another's words is ([Amendment 12](#amendment-12-2026-12--a-sets-save-and-the-toasts-and-reports-it-raises)).
- **An empty message from the console process counts as none**, so the page says its own sentence in its place. The kept plan's word for no reason given is gone, since nothing could reach it.
- **The word typed to confirm is kept as the page checks it** ([Amendment 14](#amendment-14-2026-12--the-peers-dialogs-and-a-word-typed-to-confirm)). The command named in the keep-plan button's tooltip is kept as the command line spells it.
- **A kept run is said in the Maintenance view's words** for where a run writes and how.

**What moved.** 97 words in 114 forms:
- ten of the review;
- thirty-seven of what a plan says;
- twenty-two of a run's result and the resume it offers;
- fifteen of a kept plan's review;
- six of a resume's;
- seven of the toasts and the sentences a kept plan falls back on.

`Page.resx` holds 1539.

**What holds it.**

- `Web.DomTests/RestoreReviewPseudoLocalisedDomTests` reads the review in a browser asking for `qps-ploc`, with the console process's answers routed through the page:
  - a plan on its way;
  - a plan that says all a plan can, to a folder and to where its files came from;
  - a backup not proven where it is read, its check counted, failed, under way, of another backup, and unknown;
  - no plan made;
  - the plan kept, the console process dropping it, and refusing it in its words and in none;
  - the run refused;
  - a run complete with all a result can say;
  - runs failed, cancelled, partial, and of an outcome this page has no word for;
  - the resume a result offers, on its way, planned, not planned and refused;
  - a kept plan on its way, dropped, refused in the console process's words and in none, changed with and without its time, as kept with its folder opening a file wider, its run refused and the resume its failed run offers refused, and as kept of all of a backup to where its files came from;
  - a resume on its way, planned, not planned and refused, and its result's offer naming the check under way of another backup, counted and not.

  No word is cut short, and none is English the page wrote. Set aside: the service's and the console process's words, a set's, a destination's and a file's name, a path, a backup's and a run's identity, the word typed to confirm, a date and a time. The wizard is marked with the pseudo culture and nothing inside it marks itself. Each heading, line, label, figure, button and toast said from the words is one word whole. A browser naming no language reads every part in English, unmarked.
- `Web.DomTests/RestoreStepsPseudoLocalisedDomTests` reads the review under the wizard's mark.
- `Web.DomTests/RestoreWizardDomTests`, `Web.DomTests/RestoreKeptPlanDomTests` and `Web.DomTests/RestoreUnfinishedDomTests` read each count in its form.
- **The red** was the review in English and unmarked. Its English twin was recorded from today's page. It passes save for the counts said in one form, and this machine's archive, which today's page names by the service's token.
- **A hundred and ninety-three mutants put back a fault each**, and every one failed a test. Two failed only after the test walked a kept plan's resume being refused, and a check under way of another backup that has counted nothing. Three put back in English words of the earlier steps that this step's code says, and failed those steps' test. The faults:
  - the wizard not marked, and its heading marking itself;
  - each toast said from the words unmarked, and the console process's words marked as the page's or passed over for its sentence;
  - each outcome said in its token, an outcome this page has no word for dropped, and the outcome's signs swapped;
  - each count said in the wrong form:
    - what a result read around, found in place, resumed within and restored as an earlier version;
    - what a plan finds missing, archived, earlier and opened wider;
    - the blobs a copy serves, and what a kept plan holds;
  - a hole dropped or swapped: where a run wrote and its receipt, the review's time and source, a kept run's backup and place, a resume's run, files and folders, the copy's own blobs, a check and the newest backup proven, the backup offered, and a kept file's name;
  - a branch swapped: free space and none, working space and a disk, planning and no plan, the review's place and its answer to a file there, a kept plan's time and none, a failed check and a counted one, none proven and the newest, and a backup by its time and its identity;
  - this machine's archive named by an older service's token, the service's notes held to the page's words, a volume's line not set apart, a kept run's way dropped, the proven backup offered to a resume, and a resume not planned said planning;
  - each word put back in English, one at a time.

**What remains.**
- What a kept plan and a resume say before the wizard opens.
- The snapshot browser.
- What removing a set says.

## Amendment 24 (2026-12) — the snapshot browser, and what a kept plan and a resume say before the wizard opens

These move:
- the snapshot browser, which lists what a backup holds, folder by folder:
  - its heading, and the line naming the backup on show;
  - the steps to the backups before and after it, and the path to the folder on show;
  - the table's headings, each entry's kind, and the badges of what is new, changed and deleted;
  - what is said of a folder with nothing in it;
  - the buttons that restore an entry, the folder or the whole backup, view the backup before it, and close it;
- the toast a listing's refusal raises;
- the toast raised when a kept plan chosen as a file plans a backup no set here holds;
- the toasts a resume raises before the wizard opens, when the service names no restore runs and when the run is no longer left unfinished.

**Decision.**

- **The browser is marked with the words' language**, and nothing inside it marks itself.
- **The line naming the backup on show is one sentence with holes**: its identity, when it was taken, and what its changes are measured against. A language orders them as it says them. When the page lists no row of the backup, as for one viewed from the backup after it, a sentence of its own says it without the time.
- **A step to the backup before or after says how long ago it was taken** in a hole. When there is none, it is said in a word of its own.
- **Each entry's kind is said in words**: folder, file, link and special file. An entry of a kind this page has no word for keeps the sign that says nothing.
- **What the service says is its own.** That covers:
  - a file's and a folder's name;
  - the path's steps below the backup's top folder;
  - a backup's identity;
  - a time;
  - why a listing was refused.

  A refusal is said after the words for what was refused, as every refusal the page raises is.
- **A kept plan's file and the backup it plans are holes** in the toast that says no set here holds it.
- **Each toast said from the words is marked whole** ([Amendment 12](#amendment-12-2026-12--a-sets-save-and-the-toasts-and-reports-it-raises)).

**What moved.** 33 words:
- thirty of the snapshot browser;
- one of a kept plan chosen as a file;
- two of a resume.

`Page.resx` holds 1572.

**What holds it.**

- `Web.DomTests/SnapshotBrowserPseudoLocalisedDomTests` reads, in a browser asking for `qps-ploc`:
  - a backup whose top folder holds a file changed, a folder new, a link, a special file and an entry of a kind this page has no word for, with a file the backup before it held;
  - a folder with nothing in it;
  - the oldest backup, with none before it to compare against, and the newest, with none after it;
  - a backup the page lists no row of, viewed from the backup after it;
  - a listing refused;
  - a kept plan of a backup no set here holds;
  - a resume asked of a service that names no runs, and of a run no longer left unfinished.

  No word is cut short, and none is English the page wrote. Set aside: a file's and a folder's name, a backup's identity, a date, a time, and what the service says. The browser is marked with the pseudo culture and nothing inside it marks itself. Each heading, line, label, button and badge said from the words is one word whole, and each toast said from them is marked whole. A browser naming no language reads every part in English, unmarked.
- **The red** was the browser in English and unmarked. Its English twin was recorded from today's page and passes as it stands: the browser's English is unchanged.
- **Fifty-three mutants put back a fault each**, and every one failed a test. The faults:
  - the browser not marked, and its heading marking itself;
  - each toast said from the words unmarked;
  - a hole dropped or swapped: when the backup on show was taken and what it is measured against, its identity, the previous backup's, how long ago the backups before and after it were taken, and a kept plan's file and backup;
  - a branch swapped: a step to a backup said as none, new and changed, a folder and a file, and this folder and this snapshot;
  - a link not said to be one, an entry gone said without its tooltip, and the column of buttons unnamed;
  - each word put back in English, one at a time.

**What remains.**
- What removing a set says.

## Amendment 25 (2026-12) — what removing a set says, and the page's ways of writing English gone

These move:
- the confirmation of a set's removal;
- the toast its refusal raises;
- the report of what the service did.

With them goes the last part of the page that wrote its own English, and so do the page's ways of writing it.

**Decision.**

- **The confirmation is marked with the words' language as one region**, and nothing inside it marks itself.
- **The set's name is a hole** in the line under the heading and in the label of the field it is typed in. It is typed to confirm as the page checks it ([Amendment 14](#amendment-14-2026-12--the-peers-dialogs-and-a-word-typed-to-confirm)).
- **Every refusal a request raises is said from the words.** Where the page names what was refused, the refusal says it; where it names nothing, it says that the service refused. The service's reason is a hole, said as it came.

  Twenty requests named nothing they asked. Among them are the configuration's lists, the diagnostics and the log, a backup's folders in the restore wizard, and the closing of a backup opened to restore from. A refusal of any of them was written in English and unmarked. Each is now said in the words and marked whole.
- **Every report is marked whole.** Its title and lead are the page's words, and the lines under them are the service's, said as they came. The page no longer marks a report's Close, or its sentence for a report of nothing, where each is drawn.
- **No request and no report is told whether it is said from the words**, since each now is. A toast is still told, since a toast can be wholly another's words. Such a toast marks only what the page says of every toast, its count and its Dismiss ([Amendment 12](#amendment-12-2026-12--a-sets-save-and-the-toasts-and-reports-it-raises)).

**What moved.** 7 words. `Page.resx` holds 1579.

**What holds it.**

- `Web.DomTests/SetRemovalPseudoLocalisedDomTests` reads, in a browser asking for `qps-ploc`:
  - the confirmation of a set's removal;
  - the removal refused twice;
  - the set removed, and the report of what the service did;
  - the configuration's lists refused as the page reads them again, a refusal for which the page names nothing that was asked.

  No word is cut short, and none is English the page wrote. Set aside: the set's name, the name typed to confirm, and what the service says. The confirmation and the report are marked with the pseudo culture and nothing inside them marks itself. Each heading, line, label and button said from the words is one word whole, and so is each toast and its count. A browser naming no language reads every part in English, unmarked.
- `Web.DomTests/ViewActionsPseudoLocalisedDomTests` now sets a log level twice, so a toast wholly the service's words is held to marking its count where it is drawn.
- `Web.DomTests/SetSavePseudoLocalisedDomTests` no longer reads a set's removal as the part not yet moved.
- **The red** was the confirmation in English and unmarked. Its English twin was recorded from today's page and passes as it stands: the English is unchanged.
- **Twenty-six mutants put back a fault each**, and every one failed a test. The faults:
  - the confirmation not marked, and its heading marking itself;
  - the set's name dropped from the line under the heading and from the label;
  - a refusal's toast unmarked, joined outside the words, saying nothing of what was refused, or dropping the service's reason, and the removal's refusal said as one of no request;
  - a done toast unmarked;
  - a report not marked, its Close or its sentence for nothing marking itself, and a report of nothing said as nothing;
  - a toast's count left unmarked when the toast is another's words, and marked again when it is the page's;
  - the removal's report headed with its refusal, or without the service's lines;
  - each word put back in English, one at a time.

**What remains.**
- §5: the service's words, in a language of their own.

## Amendment 26 (2026-12) — the page is declared in its words' language

This is §4's last step. Since [Amendment 25](#amendment-25-2026-12--what-removing-a-set-says-and-the-pages-ways-of-writing-english-gone) no part of the page writes its own English. Since [ADR-0238](0238-a-request-is-answered-in-the-language-its-caller-reads.md) the service answers in the page's language, and it names the language of what it said before anyone asked. The page now takes its words' language.

**Decision.**

- **The page is declared in its words' language** as its script starts, before it draws a part. The markup still declares English. It writes no words of its own, so nothing is read in English before the script declares the page.
- **No part said from the words marks itself.** These lose their marks:
  - the views' regions and the shell's bar;
  - the dialogs, the gates and the restore wizard;
  - the reports and the toasts;
  - the folder picker.

  No part of the markup marks a language. The page's way of marking a part with the words' language is gone.
- **A part in another language says which**, as ADR-0238 has the page mark it:
  - a notice's message, a job's detail and a receipt's reasons, each in the language it was said in;
  - a ledger's words, and the parts a set's warnings and an answer's lines quote, each in the language it was kept with;
  - what a snapshot keeps, what fills a log record and an exception's message, each as of a language not known;
  - a log record's template, in English.

  Where that language is the page's, nothing is marked.
- **A toast wholly an older service's answer is of a language not known.** A service before 1.117 answers in its own culture. The console's host passes its refusals on as its own message ([ADR-0238 Amendment 1](0238-a-request-is-answered-in-the-language-its-caller-reads.md#amendment-1-2026-12--an-answer-marked-as-the-words-language)), and the page cannot tell either from the host's own words. Such a toast's text is marked as of a language not known. The count the page says inside the text is marked with the words' language. Its Dismiss sits outside the text and is unmarked, in the page's language.
- **A part said from the words with an older service's answer in a hole** stays in the page's language, as ADR-0238 Amendment 1's Consequences say.

**What holds it.**

- `Web.DomTests/ShellPseudoLocalisedDomTests` opens the console in a browser asking for `qps-ploc`. It finds the page declared in that language, the link past the bar and the bar reading in it with no mark of their own, and nothing in the page's body marked. A browser naming no language finds the page declared English.
- `Web.DomTests/ViewActionsPseudoLocalisedDomTests` describes a service at 1.116 and sets a log level twice. It does so in a browser asking for `qps-ploc` and in one naming no language. Each reads:
  - the toast's text, marked as of a language not known;
  - its count, marked with the words' language;
  - its Dismiss, unmarked and in the page's language.
- `Web.DomTests/DestinationDialogPseudoLocalisedDomTests` and `Web.DomTests/MaintenanceActionsPseudoLocalisedDomTests` describe an older service. In either browser they read a toast wholly the console host's words as of a language not known.
- `Web.Tests/ConsolePageWordsTests` holds that no part of the markup marks a language of its own.
- Every walk of the console in another language reads a part's language as the browser does, through `Web.DomTests/PageLanguage`. That is the language of the nearest element that marks one, together with the element itself where it is nearer than the page. A part said from the words is held to take the page's language, so a part marked again with it fails.
- **The red** was in a browser asking for `qps-ploc`: the page declared English, and an older service's toast marking only its count and Dismiss.
- **18 mutants put back a fault each**, and every one failed a test. The faults:
  - the page not declared, or declared English whatever its words;
  - a view, the shell's bar, a dialog, a report, the wizard or the folder picker marked with the words' language;
  - a part in the page's language marked with it;
  - an older service's toast left unmarked or marked with the words' language, and every toast marked as of a language not known;
  - its count left unmarked, and every toast's count marked;
  - its Dismiss marked;
  - in the markup, a view marked as a part and the shell's bar marked English, each read by the markup's test, the second also in a browser.

**What remains.** Nothing. Every part of the page is said in the words, and the page is declared in their language.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted (partly built) | The console's page says its words from `Page.resx`, which the host gives as a module at `/words.js` in the first language the browser names that has words, English otherwise. `Web/ConsoleWords` chooses and writes it, `eng/generate-resources.py` writes its pseudo-localised form, and the markup and script name each word by key. The parts said from the words are marked with their language while the page is declared English. The shell moved first, held by `Web.Tests/ConsoleWordsTests`, `Web.Tests/ConsolePageWordsTests` and `Web.DomTests/ShellPseudoLocalisedDomTests`. The service's words in a language of their own are not decided. |
| 2026-12 | Accepted (partly built) | [Amendment 1](#amendment-1-2026-12--the-notices-view-with-holes-and-times): the Notices view moved, the first part with holes, filled by position, and the first to say how long ago in the words, through a worded twin of the English helper the unmoved parts keep. Dates and numbers stay the browser's. Its region is named by a word and marked as a part, and the title names a moved view in the words. Held by `Web.DomTests/NoticesPseudoLocalisedDomTests` and `Web.Tests/ConsolePageWordsTests`; 11 of 11 mutants killed |
| 2026-12 | Accepted (partly built) | [Amendment 2](#amendment-2-2026-12--the-jobs-view-a-helper-said-where-it-stands-and-counts): the Jobs view moved, 67 words. A helper is said in the words where it stands, its English unchanged, and Amendment 1's worded twin is gone; no translation of `Page.resx` is added until every part has moved. A word that says a count has a form for each plural category, and a word inside markup takes markup in its holes. A size's number is the browser's and its unit a word. Held by `Web.DomTests/JobsPseudoLocalisedDomTests` and `Web.Tests/ConsolePageWordsTests`; 17 of 17 mutants killed |
| 2026-12 | Accepted (partly built) | [Amendment 3](#amendment-3-2026-12--the-snapshots-view-lists-and-spans): the Snapshots view moved, 49 words. A list is parted as the words' language parts one, and a span of time is said a unit at a time with a word that orders two. A choice the service makes is said whole for each answer it gives, and one this page does not know as it came. Held by `Web.DomTests/SnapshotsPseudoLocalisedDomTests` and `Web.Tests/ConsolePageWordsTests`; 20 of 20 mutants killed |
| 2026-12 | Accepted (partly built) | [Amendment 4](#amendment-4-2026-12--the-diagnostics-view-and-the-configurations-spellings): the Diagnostics view moved, 36 words. The configuration's spellings are said as written, each in a word's hole, and a record is the log's. The ring's size and the files kept are counts, so the view says "1 record". Held by `Web.DomTests/DiagnosticsPseudoLocalisedDomTests` and `Web.Tests/ConsolePageWordsTests`; 16 of 16 mutants killed |
| 2026-12 | Accepted (partly built) | [Amendment 5](#amendment-5-2026-12--the-maintenance-view-and-the-receipts-words): the Maintenance view moved, 107 words. A receipt's kind, role and state and a restore's outcome are words, one the page does not know shown as it came; a depth's name is the command line's spelling; what became of a restore's files is said a count at a time and listed. Held by `Web.DomTests/MaintenancePseudoLocalisedDomTests` and `Web.Tests/ConsolePageWordsTests`; 25 of 25 mutants killed |
| 2026-12 | Accepted (partly built) | [Amendment 6](#amendment-6-2026-12--the-overviews-frame-a-part-smaller-than-a-view): the Overview's frame moved, 12 words, the first part smaller than a view: each moved element is marked with the words' language where it is drawn, and the view's region is marked and named by a word only once all of it has moved. What the service says a window or a limit is stays its own text. Held by `Web.DomTests/OverviewPseudoLocalisedDomTests`; 15 of 15 mutants killed |
| 2026-12 | Accepted (partly built) | [Amendment 7](#amendment-7-2026-12--a-sets-card-its-frame): a set's card's frame moved, 70 words in 88 forms, each part marked where it is drawn and the destinations' rows not yet. A sentence a count changes is a word for each form it takes, the punctuation that joins two is a word's, and the glance groups the derived states by the keys they name. What the service said stays its own text. Held by `Web.DomTests/SetCardPseudoLocalisedDomTests`; 23 of 23 mutants killed |
| 2026-12 | Accepted (partly built) | [Amendment 8](#amendment-8-2026-12--a-sets-destinations-and-the-overview-wholly-moved): a set's destinations moved, 91 words in 115 forms, and with them the whole Overview: its region is marked and named by a word, and its parts no longer mark themselves. A destination's state, failure domain and possession are words over the service's tokens; its kind, a drill's own words, an archived object, a blob, a backup's identity, a verb and a store's prefix stay as they came. A count is said in full. Held by `Web.DomTests/DestinationRowPseudoLocalisedDomTests`; 26 of 26 mutants killed |
| 2026-12 | Accepted (partly built) | [Amendment 9](#amendment-9-2026-12--the-configuration-view-and-every-view-moved): the Configuration view moved whole, 82 words in 84 forms, so every view is said in the words and marked and named by a word. A field's examples and default, a schedule, a kind, an address and a setting's value stay the configuration's spellings in holes; a pairing's role is a word over the service's token, and a set's rules are counted. The loading card the view never showed goes. Held by `Web.DomTests/ConfigurationPseudoLocalisedDomTests`; 27 of 27 mutants killed, two after the test was tightened |
| 2026-12 | Accepted (partly built) | [Amendment 10](#amendment-10-2026-12--what-the-set-editor-says-a-set-is): what the set editor says a set is moved, 70 words in 78 forms, the first of the dialogs: an existing set's summary, the new-set wizard's note of what Create leaves, and an adoption's preview, each marked where it is drawn. A schedule is said a unit at a time and a retention a clause at a time, and the adoption's lines keep their column in the words' language. What only a new set showed goes from the summary. Held by `Web.DomTests/SetSummaryPseudoLocalisedDomTests` and `Web.DomTests/AdoptionPreviewPseudoLocalisedDomTests`; 49 of 49 mutants killed |
| 2026-12 | Accepted (partly built) | [Amendment 11](#amendment-11-2026-12--the-set-editor-said-whole): the set editor moved whole, 129 words in 140 forms: each part's dialog, the new-set wizard, the folder tree, the rules, the destinations' choices, what the service says of the draft, the volumes and the comparison of what a backup would capture. The editor is marked as one region; the comparison beside words not yet moved, and the restore wizard's folder toggle, are marked where they are drawn. A field inside a label is a hole, and what the ticks select is counted. Held by `Web.DomTests/SetEditorPseudoLocalisedDomTests`; 65 of 65 mutants killed, one after the test was tightened |
| 2026-12 | Accepted (partly built) | [Amendment 12](#amendment-12-2026-12--a-sets-save-and-the-toasts-and-reports-it-raises): a set's save moved, 40 words in 42 forms: the confirm step, a saved set's report, What changed and every toast the set editor raises, and what every toast and report says of itself (its Dismiss, its count, its Close). The confirm step, and a report or a toast said from the words, are marked whole; one not yet moved marks what it says of itself where it is drawn. The files the rules stop capturing are counted. Held by `Web.DomTests/SetSavePseudoLocalisedDomTests`; 55 of 55 mutants killed, five after the test was tightened |
| 2026-12 | Accepted (partly built) | [Amendment 13](#amendment-13-2026-12--a-destinations-dialog-and-the-folder-picker): a destination's dialog moved, 86 words: the dialog for each kind, what a bucket's and a container's fields say of a held credential, the dialog's checks, refusals, toasts and reports, the removal, a credential not stored and the folder picker. The dialog and the removal are marked as regions; the picker takes the mark of where it is drawn, and carries its own in the restore wizard; a toast wholly the console process's words is not marked. Held by `Web.DomTests/DestinationDialogPseudoLocalisedDomTests`; 112 of 113 mutants killed, one after the test was tightened; the survivor equivalent |
| 2026-12 | Accepted (partly built) | [Amendment 14](#amendment-14-2026-12--the-peers-dialogs-and-a-word-typed-to-confirm): the peers' dialogs moved, 72 words: issuing, showing, copying and revoking an invite, pairing and the pairing made, ending a pairing, re-pointing a replica and acknowledging a claim, with their checks, refusals, toasts and reports. Each dialog is marked as a region. A word typed to confirm is a token the page checks, kept as it spells it in the label's hole; a part said in bold within a sentence is a word of its own. Held by `Web.DomTests/PeerDialogsPseudoLocalisedDomTests`; 95 of 96 mutants killed, the survivor equivalent |
| 2026-12 | Accepted (partly built) | [Amendment 15](#amendment-15-2026-12--the-maintenance-views-confirmations-and-what-its-actions-answer): the Maintenance view's confirmations and what its actions answer moved, 55 words in 59 forms: applying retention, deleting a snapshot and restarting the service, with their refusals, toasts and reports, and the verification's, check's, destination verification's, sync's, dry run's and configuration's toasts and reports. Each confirmation is marked as a region; a toast wholly the console process's words is not marked; a reason and the advice after it are joined by a word; a verification's counts say each form, so its English changes. Held by `Web.DomTests/MaintenanceActionsPseudoLocalisedDomTests`; 110 of 110 mutants killed, two after the test was tightened |
| 2026-12 | Accepted (partly built) | [Amendment 16](#amendment-16-2026-12--a-jobs-dialog-its-reports-and-the-passphrase-gate): a job's dialog, its reports and the passphrase gate moved, 57 words in 69 forms: the dialog that shows a run and the run's report, what a run changed and could not capture with their refusals, and the gate before each look at a backup's files with a word for each look. The dialog and the gate are marked as regions; when the console process says no reason, each place that asked says so in its own words; a run's counts say each form and its time taken is said by the span words, so its English changes. Held by `Web.DomTests/JobDialogPseudoLocalisedDomTests`; 90 of 90 mutants killed, two after the test was tightened |
| 2026-12 | Accepted (partly built) | [Amendment 17](#amendment-17-2026-12--what-the-views-other-actions-answer): what the views' other actions answer moved, 36 words in 38 forms: a set's backup, full walk and full backup with its confirmation, a job's cancellation, a drill's report, a log level and a diagnostic bundle, a notice's files and acknowledgements, and retiring staging and upgrading a format with their confirmations. The confirmations are marked as regions; a word typed to confirm is kept as the page checks it; a sentence naming another part says that part's word; a bundle's counts say each form, so its English changes. Held by `Web.DomTests/ViewActionsPseudoLocalisedDomTests`; 74 of 74 mutants killed, two after the test was tightened |
| 2026-12 | Accepted (partly built) | [Amendment 18](#amendment-18-2026-12--letting-a-restore-or-a-receipt-go-and-what-a-kept-restore-did-not-restore): letting a restore or a receipt go, and what a kept restore did not restore, moved, 56 words in 65 forms: the dialogs that let one or every restore left unfinished or receipt go, with their lists and days, what letting go says, and the report of what a kept restore did not restore. Each dialog is marked as a region; what stays is said one sentence per reason joined by a word; a file's outcome is a word of its own, and one the page does not know is said as it came. Held by `Web.DomTests/LettingGoPseudoLocalisedDomTests`; 92 of 92 mutants killed, four after the test was tightened |
| 2026-12 | Accepted (partly built) | [Amendment 19](#amendment-19-2026-12--making-a-set-write-only-finding-a-destinations-backups-and-adopting-one): making a set write-only, finding a destination's backups, and adopting one moved, 33 words: the write-only ceremony, the dialog that lists a destination's backups, and the passphrase before an adoption with what it answers and its report. Each dialog is marked as a region; the two ceremonies share their warning and their unsaid refusal; a refusal in the console process's words is its own. Held by `Web.DomTests/CeremoniesPseudoLocalisedDomTests`; 63 of 63 mutants killed |
| 2026-12 | Accepted (partly built) | [Amendment 20](#amendment-20-2026-12--what-the-page-says-when-nothing-answers-its-title-and-the-service-settings-save): what the page says when nothing answers, its title, and the service settings' save moved, 11 words: the stale banner before and after first contact, the title's frame around the screen and the machine, the page's sentences when a command gets no answer, and the settings' save. The banner is marked as a region of the shell; the title is said unmarked; a failed command's message says whose words it is. Held by `Web.DomTests/ConnectionPseudoLocalisedDomTests`; 27 of 27 mutants killed |
| 2026-12 | Accepted (partly built) | [Amendment 21](#amendment-21-2026-12--the-page-that-asks-for-its-key-the-sign-in-screen-and-the-setup-ceremony): the page that asks for its key, the sign-in screen and the setup ceremony moved, 55 words: the key's gate, the sign-in screen for the first account and after, and setup's three steps with their toasts and report. Each gate is marked as a region; a sentence naming a command sets it apart as code; a failed command's message says whose words it is wherever it is shown alone. Held by `Web.DomTests/GatesPseudoLocalisedDomTests` and `Web.Tests/ConsolePageWordsTests`; 86 of 86 mutants killed, one after tightening |
| 2026-12 | Accepted (partly built) | [Amendment 22](#amendment-22-2026-12--the-restore-wizards-first-five-steps): the restore wizard's first five steps moved, 80 words in 84 forms: the wizard's frame, the passphrase's check, the source, the date, the files and the target, with the toasts they raise and the checks a kept plan and a resume make of the source. The wizard is marked on these steps, and on the review only its heading and steps are; a count is said in each plural form. Held by `Web.DomTests/RestoreStepsPseudoLocalisedDomTests`; 113 of 113 mutants killed, three after tightening |
| 2026-12 | Accepted (partly built) | [Amendment 23](#amendment-23-2026-12--the-restore-wizards-review-its-plan-its-run-and-its-result): the restore wizard's review, its plan, its run and its result moved, 97 words in 114 forms: the review of a fresh plan, a kept plan and a resume, what a plan says, a run's result and the resume it offers, and the toasts the review's actions raise. The wizard is marked on every step; a count is said in each plural form, a run's outcome and this machine's archive in words. Held by `Web.DomTests/RestoreReviewPseudoLocalisedDomTests`; 193 of 193 mutants killed, two after tightening |
| 2026-12 | Accepted (partly built) | [Amendment 24](#amendment-24-2026-12--the-snapshot-browser-and-what-a-kept-plan-and-a-resume-say-before-the-wizard-opens): the snapshot browser moved, with what a kept plan and a resume say before the restore wizard opens, 33 words: the browser's heading, its line naming the backup on show, its steps, table, kinds, badges and buttons, and the toasts a listing's refusal, a kept plan of a backup no set here holds and a resume raise. The browser is marked as one region. Held by `Web.DomTests/SnapshotBrowserPseudoLocalisedDomTests`; 53 of 53 mutants killed |
| 2026-12 | Accepted (partly built) | [Amendment 25](#amendment-25-2026-12--what-removing-a-set-says-and-the-pages-ways-of-writing-english-gone): removing a set moved, the last part of the page that wrote its own English, 7 words: its confirmation, its refusal and its report. Every refusal a request raises and every report is said from the words, and the page's ways of writing English are gone. Held by `Web.DomTests/SetRemovalPseudoLocalisedDomTests`; 26 of 26 mutants killed. §5 is not decided. |
| 2026-12 | Accepted (partly built) | §5 decided by [ADR-0238](0238-a-request-is-answered-in-the-language-its-caller-reads.md): a request names its caller's language (contract 1.117), and the service and the console's host answer in it. The page taking its words' language, §4's last step, waits on ADR-0238 §5. |
| 2026-12 | Accepted (built) | [Amendment 26](#amendment-26-2026-12--the-page-is-declared-in-its-words-language): §4's last step, and with it the whole record. The page is declared in its words' language as its script starts, and no part said from them marks its own; a part in another language says which, as ADR-0238 has the page mark it. A toast wholly an older service's answer is of a language not known, its count in the words. Held by `Web.DomTests/ShellPseudoLocalisedDomTests`, `Web.DomTests/ViewActionsPseudoLocalisedDomTests`, `Web.Tests/ConsolePageWordsTests` and every walk in another language through `Web.DomTests/PageLanguage`; 18 of 18 mutants killed |
| 2026-12 | Accepted (built; related) | [ADR-0031 Amendment 111](0031-exception-messages-are-resources.md#amendment-111-2026-12--the-pseudo-localised-run-reaches-the-web-console-and-nothing-is-owed): this record's walks in a browser asking for the pseudo culture are the pseudo-localised run's reading of the web console, the one surface ADR-0031 named as unread. With them nothing is owed, and ADR-0031 is built |
