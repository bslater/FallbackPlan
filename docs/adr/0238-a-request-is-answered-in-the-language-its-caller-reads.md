# ADR-0238 — A request is answered in the language its caller reads

**Status:** Accepted (partly built)
**Date:** 2026-12
**Requirements:** NFR-UX-002 (user-facing strings externalised for localisation), NFR-UX-001 (the language of the page and of its parts, WCAG 3.1.1 and 3.1.2)
**Related:** [ADR-0237](0237-the-consoles-words-reach-the-browser-in-its-language.md) (§5, which this decides, and §4, the page taking its words' language), [ADR-0031](0031-exception-messages-are-resources.md) (every message a resource; [Amendment 98](0031-exception-messages-are-resources.md#amendment-98-2026-12--the-pseudo-localised-run)'s pseudo-localised build), [ADR-0028](0028-service-boundary-and-deployment-topologies.md) (the command contract and its frames), [ADR-0036 Amendment 57](0036-local-web-console.md#amendment-57-2026-12--a-part-said-in-another-language-says-so) (the language of a page's parts)

**Built:** §1 to §3. A request frame names its caller's language (contract 1.117), and the service answers each request under it, through `Api/Transport/RequestLanguage`. The console's host takes each browser request's language from `Accept-Language` as it chooses the page's words. §4, by [Amendment 1](#amendment-1-2026-12--an-answer-marked-as-the-words-language): the page marks a toast wholly made of an answer as its words' language, from a service at 1.117. §5, for a notice, by [Amendment 2](#amendment-2-2026-12--a-notice-keeps-the-language-it-was-said-in): a notice keeps the language its message was said in (contract 1.118), and the page marks the message with it. §5, for a job's detail, by [Amendment 3](#amendment-3-2026-12--a-jobs-detail-keeps-the-language-it-was-said-in): a job keeps the language its detail was said in (contract 1.119), and the page marks the detail with it. §5, for a receipt, by [Amendment 4](#amendment-4-2026-12--a-kept-restore-receipt-keeps-the-language-its-run-said-its-items-in): a kept restore receipt names the language its run said its items in (receipt schema 14, contract 1.120), and the page marks why each file was not restored with it. The words a backup keeps in its snapshot say no language yet.

---

## Context

- Every message the service and the console's host say is a resource. Each project's build carries the words of the pseudo-localised culture beside its own ([ADR-0031 Amendment 98](0031-exception-messages-are-resources.md#amendment-98-2026-12--the-pseudo-localised-run)).
- A process says its messages in its own culture. The command line runs in the culture of the person who typed the command. The service and the console's host run in the machine's.
- The person reading the console is at the browser. [ADR-0237](0237-the-consoles-words-reach-the-browser-in-its-language.md) gives the page its words in the first language the browser names that has words. What the service answers, and what the console's host says for itself, still come in the machine's culture. ADR-0237 §5 left this undecided.
- The command contract carried no language. A request was answered in the culture the service ran in, for every caller alike, so a person at a command line in one culture was answered by a service in another in its own.
- Some of what the page shows was said before anyone asked for it: a notice, a job's lines, a receipt, the log. It was said in the service's culture when it was made.

## Decision

### 1. A request names the language of the one who asked

A request frame carries `language`: the caller's UI culture, by name (contract 1.117). A client sends the culture of the code that asks, as it stands when the request is sent. The invariant culture names none.

### 2. The service answers in that language, where it takes it

The service says the words of its answer, a refusal's message and a result's lines, under the culture the request names. It takes:
- a culture the machine knows, by name whatever its case;
- the pseudo-localised culture, which every project's build carries.

It answers a request that names none, or one it does not take, in its own culture.

A culture is found in a table the service builds once from the cultures the machine knows. It is never made from the name on the wire. The runtime makes, and keeps, a culture for any well-formed tag, so a client naming a new one with each request would grow the service without bound.

The culture holds for its answer alone, and the connection's next request starts from the service's own. The service's jobs run on lanes started with the service, so what a job says is said in the service's culture. A word the culture has no translation for is said in English, as a resource lookup falls back.

### 3. The console's host answers a browser in the language its page is given

Each request the browser makes is answered under the culture `/words.js` chooses from its `Accept-Language` (ADR-0237 §2): the first language named that has words, English otherwise. So the host's own words, and every command it asks of the service for that browser, are said in the page's language.

### 4. The page marks what was said to it in its words' language

Not built. What the service and its host answer a browser is in the page's language, from a service at 1.117. The page will mark a part wholly made of such an answer as the words' language. From an older service it is in that service's own culture.

> **Done 2026-12** ([Amendment 1](#amendment-1-2026-12--an-answer-marked-as-the-words-language)): a toast wholly made of what the service or its host answered is marked as the words' language where the service is at 1.117, and one from an older service marks only its count and its Dismiss.

### 5. What was said before is marked with the language it was said in

Not built. A notice, a job's lines and a receipt were said when they were made, in the service's culture. The service will say which language that is, and the page will mark those parts with it.

> **Decided 2026-12** ([Amendment 2](#amendment-2-2026-12--a-notice-keeps-the-language-it-was-said-in)): each word kept keeps the language it was said in, and the service names none of its own. Since §2, a notice raised while answering a request is in that request's language. Built for a notice; a job's lines and a receipt remain.

> **2026-12** ([Amendment 3](#amendment-3-2026-12--a-jobs-detail-keeps-the-language-it-was-said-in)): built for a job's detail, the only line a job keeps. A receipt remains.

> **2026-12** ([Amendment 4](#amendment-4-2026-12--a-kept-restore-receipt-keeps-the-language-its-run-said-its-items-in)): built for a kept restore receipt, the one receipt that keeps words of its own. A peer's receipt keeps facts, and what is wrong with one is said when it is listed. What a backup kept in its snapshot, a failure's detail among it, says no language yet.

ADR-0237 §4's last step, the page taking its words' language, waits on this: only then is every part not in the page's language marked.

## Consequences

- A browser asking for a language the build has words for reads the host's and the service's answers in it, inside parts already marked as that language.
- A part wholly made of the service's or the host's answer, such as a toast it fills, is not yet marked (§4). It reads in the page's language while unmarked.

  > **Amended 2026-12** ([Amendment 1](#amendment-1-2026-12--an-answer-marked-as-the-words-language)): such a toast is marked, from a service at 1.117.

- Today the only language other than English with words is the pseudo-localised culture, so no person's console changes.
- The command line, which sends its culture, is answered in the culture of the person who typed the command.
- A log line written while answering a request, quoting a message said for that answer, quotes it in the request's language.
- Work a request starts and leaves running carries its culture with the rest of its execution context.
- The service builds its table of cultures once, at the first request that names a language.

## Alternatives considered

- **The service says which language it speaks, and the page marks its words with it.** That marks the service's words correctly, but in a language the reader did not ask for. §5 still does this, for what was said before anyone asked.

  > **Amended 2026-12** ([Amendment 2](#amendment-2-2026-12--a-notice-keeps-the-language-it-was-said-in)): §5 does not do this either. What the service kept may have been said in any caller's language, so each word keeps its own.
- **The connection names its language once, in its hello.** The console's host speaks for many browsers over connections it opens one exchange at a time, and the culture of the code that asks can change between requests. A request is where the one who asks is known.
- **The console's host translates what the service says.** The service fills its words' holes before it answers, and the host has only the result.
- **The service takes any culture the runtime can make.** The runtime makes one for any well-formed tag, and keeps it.

## Building it

1. **§1 to §3.** The tests:
   - a caller's culture is named, and the invariant culture names none;
   - the service takes a culture the machine knows, or the pseudo culture, whatever the case, and no made-up tag, private use or other name;
   - a frame from a client before 1.117 names none;
   - a command is answered under the culture its caller reads, one naming none under the service's own, and the next request from the service's own again;
   - a service started in English refuses in the pseudo culture to a caller who reads it, and in English to one naming none;
   - the console's host asks the service in the language it gives the page, and says its own words in it.
2. **§4**, the page marking what was said to it.

   > **2026-12:** done ([Amendment 1](#amendment-1-2026-12--an-answer-marked-as-the-words-language)).

3. **§5**, the service naming its own language and the page marking what was said before. Then ADR-0237 §4's last step.

   > **2026-12:** done for a notice ([Amendment 2](#amendment-2-2026-12--a-notice-keeps-the-language-it-was-said-in)), each notice keeping its own language and the service naming none. A job's lines and a receipt remain.

   > **2026-12:** done for a job's detail ([Amendment 3](#amendment-3-2026-12--a-jobs-detail-keeps-the-language-it-was-said-in)). A receipt remains.

   > **2026-12:** done for a kept restore receipt ([Amendment 4](#amendment-4-2026-12--a-kept-restore-receipt-keeps-the-language-its-run-said-its-items-in)). What a snapshot keeps remains.

> **2026-12:** step 1 done. Fifteen mutants each put back a fault, and every one failed a test:
> - either client naming no language, or the local one naming its formats' culture;
> - the service ignoring the language, setting its formats' culture, or holding the language for the connection;
> - the service taking any culture the runtime makes, a name only in its own case, no pseudo culture, or the invariant culture, and the invariant culture named;
> - the language left off the wire;
> - the console's host answering in its own culture, in English, or in the first language named.

## What remains

- §5 for what a backup keeps in its snapshot: a failure's detail, which a job's failures and a restore plan's earlier versions show. It was said when the backup ran, and the snapshot keeps no language for it. Then ADR-0237 §4's last step.

## Amendment 1 (2026-12) — an answer marked as the words' language

§4 is built. A toast wholly made of what the service or the console's host answered is marked as the words' language, where the service answers in it.

**Decision.**

- **A service at 1.117 answers in the words' language.** The page reads the contract the service last described itself at. A service at 1.117 answers each request in the language the console's host names, which is the language of the page's words (§3). An older service answers in its own culture.
- **A toast wholly an answer is marked whole from such a service**, as one said from the words is, and nothing inside it marks itself. From an older service it marks only what the page says of every toast, its count and its Dismiss, as before ([ADR-0237 Amendment 12](0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-12-2026-12--a-sets-save-and-the-toasts-and-reports-it-raises)).
- **So is an error the page makes from the host's answer**, where the page shows the answer's message alone: the host unable to reach the service or failing, and a restore plan it would not keep or hold. An error the page says from the words is marked as before, and one the page raises itself, a request it gave up for a newer one, is never shown.
- **The host's own words take the service's rule.** The host passes the service's refusal on as its own message, and the page cannot tell one from the other. The host speaks the page's language whatever the service's contract, so beside an older service the host's own words go unmarked though they are in the words' language.

**Consequences.**

- A part said from the words with an answer in a hole, such as a view, a dialog or a report, is marked as before, and the answer takes its mark. From an older service that answer is in the service's culture under a mark that is not its own, until the service names its language (§5).
- The mark holds only where a language's words cover every message the service says. A message a translation lacks is said in English, under the words' mark. The pseudo-localised build gives every message a form.

**What holds it.**

- `Web.DomTests/ViewActionsPseudoLocalisedDomTests` describes a service at this build's contract, sets a log level twice, and reads the toast marked whole, with nothing inside it marked. `AnOlderServicesAnswer_MarksOnlyItsToastsDismissAndCount` describes one at 1.116 and reads the same toast unmarked, its Dismiss and its count marked.
- Four more walks describe a service at this build's contract and read each toast wholly the service's or the host's words marked whole, with nothing inside it marked:
  - `Web.DomTests/ConnectionPseudoLocalisedDomTests`: a verification the host fails in its words, and the service settings said back by the service;
  - `Web.DomTests/GatesPseudoLocalisedDomTests`: the first account refused by the service, and the host saying the service is not listening and failing, each in its words;
  - `Web.DomTests/CeremoniesPseudoLocalisedDomTests`: an adoption the host answers in its words;
  - `Web.DomTests/RestoreReviewPseudoLocalisedDomTests`: a restore plan the host would not keep, or hold to one made now, saying why in its words.
- **The red** was those five toasts unmarked.
- **Thirteen mutants put back a fault each**, and every one failed a test:
  - an answer's toast left unmarked;
  - a service at 1.116 taken to answer in the words, only one past 1.117, or every service;
  - an error made from the host's answer left unmarked, whether for any answer, for the service unreachable, or for an answer the host could not give;
  - a kept plan the host would not keep, or hold, left unmarked where the host said why;
  - an answer's count or Dismiss marked again inside its mark;
  - an older service's toast's count or Dismiss left unmarked.

## Amendment 2 (2026-12) — a notice keeps the language it was said in

§5 is decided, and built for a notice. A notice keeps the language its message was said in, and the page marks the message with it.

**Decision.**

- **Each word kept keeps its language. The service does not name one of its own.** §5 had the service say which language it speaks. But since §2, a word said while answering a request is in that request's language. A notice raised while answering one is in its caller's language: a restore that found damage, a run left unfinished, a retention pass held back. Other notices are in the service's culture. One language for the service would mark some of them wrongly.
- **It is the language of the words, not the culture asked for.** A culture the build has words for is said in them. Otherwise it is said in the words of the nearest culture above it that has them, or in English where none does. So a notice said under a culture without words keeps English. `Domain/SaidLanguage` answers this from its own project's words. Every project's build carries the same languages ([ADR-0031 Amendment 98](0031-exception-messages-are-resources.md#amendment-98-2026-12--the-pseudo-localised-run)).
- **A notice keeps its language when it is raised, and again when its message is refreshed** (contract 1.118). Words that read the same in two languages keep the one that said them last. A notice kept before notices kept a language says none.
- **The page marks a notice's message with its language** where that is not the language of its words. A message with no language, from an older service or kept before, is marked as of a language not known. Two tags that differ only in case are one language, because a service and its console may be on different machines.

**Consequences.**

- In the pseudo-localised culture, a reader sees an English notice marked as English and a pseudo-localised one unmarked. In English, the marks are the other way round.
- A notice already on record has no language until it is raised again. Until then its message is marked as of a language not known, as is every notice from an older service.
- The command line shows a notice as before, because a terminal has no mark for a language.

**What holds it.**

- `Domain.Tests/SaidLanguageTests` checks the language for each kind of culture:
  - the pseudo-localised culture is said in its own words;
  - a culture without words, English in any region, and the invariant culture are said in English;
  - the language follows the UI culture, not the formats' culture.
- `Application.Tests/NoticeStoreTests` checks what a notice keeps:
  - a notice keeps the language its message is said in;
  - raised again in another language, even in the same words, it keeps the new one;
  - a notice kept before says none, and a notice's language survives a restart.
- `Hosts.Tests/NoticeCommandTests`: the service lists each notice with its language.
- `Api.Tests/ContractAdditiveFieldsTests`: the field's wire name, with no language read from a pre-1.118 frame.
- `Web.DomTests/NoticesPseudoLocalisedDomTests`: the page marks each message, in a pseudo-localised browser and an English one.
- **The red** was the build, against a notice and a helper with no language, and then the page drawing no marked message.
- **Seventeen mutants each put back a fault, and sixteen failed a test:**
  - the language taken as the culture asked for, always English, or the formats' culture's;
  - a set the lookup fell back to taken for words of the culture's own;
  - a new notice keeping no language, a refreshed one keeping its old, or one refreshed in the same words saving nothing;
  - a notice with no language written with a null, or kept by its culture's name;
  - the service's listing dropping the language;
  - the page marking every message, comparing tags by their case, leaving a message of no language unmarked, comparing with the page's declared language rather than its words', or marking no message;
  - the contract left at 1.117.

  The one that lived took no culture's words from the culture above it. No culture the build has words for has one below it, so no culture can tell the two apart until a translation for a regional language lands.

## Amendment 3 (2026-12) — a job's detail keeps the language it was said in

§5 is built for a job's lines. A job keeps one line, its detail, and it keeps the language that line was said in, as a notice does ([Amendment 2](#amendment-2-2026-12--a-notice-keeps-the-language-it-was-said-in)). The page marks the detail with it.

**Decision.**

- **A job's detail keeps the language of its words** (contract 1.119). The language is kept each time a detail is said: when a run settles, is suspended, resumes or is cancelled, and when a starting service settles a run left unfinished. `Domain/SaidLanguage` names it as it does for a notice. A run says its detail in the service's culture, because its lane started with the service (§2). A request that cancels a run before it started, or settles one no longer live, says why in the request's language. So two rows can differ.
- **A transition that says nothing keeps the detail and its language.** The row keeps both, as it always kept the detail. A row that has never said anything is in no language, and the page marks none.
- **The page marks a job's detail with its language** where that is not its words' language. It marks the detail in the history, on a paused card, and in a run's report, where an older row shows only its detail. A detail with no language, from an older service or a row kept before, is marked as of a language not known.
- **A resumed run's row says so in a word.** It said `resumed` in English whatever the run's language, so it would have been kept as a word of another language. The agent's words go from 914 to 915 ([ADR-0031](0031-exception-messages-are-resources.md)).

**Consequences.**

- A row already on record has no language until its run next says something. Until then its detail is marked as of a language not known, and so is every row from an older service.
- In the job dialog, an older record's detail is the one part marked otherwise than the dialog. Every other part says nothing in a language of its own.
- The command line shows a job as before, because a terminal has no mark for a language.

**What holds it.**

- `Application.Tests/JobDetailLanguageTests` checks what a row keeps:
  - a detail keeps the language it is said in, English for a culture the build has no words for;
  - a transition that says nothing keeps the detail and its language, and one that says the same words in another language keeps the new one;
  - a row settled by a starting service keeps the language its reason is said in;
  - a row kept before says none, none is written for it, and a row's language survives a restart.
- `Hosts.Tests/JobsVerbServiceTests`: the service lists each job with its detail's language, and a row that says nothing with none.
- `Hosts.Tests/PreemptionTests`: a resumed run, held while it runs on again, says so in a word of its lane's language, and its row keeps that language.
- `Api.Tests/ContractAdditiveFieldsTests`: the field's wire name, with no language read from a pre-1.119 frame.
- `Web.DomTests/JobsPseudoLocalisedDomTests` checks the page's marks, in a pseudo-localised browser and an English one. It covers the history, a paused card with a detail and one without, and a run's report.
- `Web.DomTests/JobDialogPseudoLocalisedDomTests`: an older record's detail is the one part of the dialog that marks itself, as of a language not known.
- **The red** was the build, against a row and a descriptor with no detail language and a scheduler with no word for a resumed run, and then the page drawing no marked detail.
- Sixteen mutants each put back a fault, and every one failed a test:
  - a transition keeping no language, dropping it when it says nothing, or naming one when it says nothing;
  - the culture's own name kept rather than its words' language;
  - a settled row keeping none, and none written as null;
  - the listing dropping it, and the contract not bumped;
  - a resumed run said in English, by its word or at the call that says it;
  - the history leaving a detail unmarked, or marking a run that says nothing;
  - a paused card leaving its detail unmarked, or marking the page's own words;
  - the report leaving the detail unmarked, or dropping its language.
  The call that says a resumed run first survived, held only by a test of the word. The test now holds a real run as it resumes.

## Amendment 4 (2026-12) — a kept restore receipt keeps the language its run said its items in

§5 is built for a receipt. A restore keeps a receipt of what became of each file, and the console shows what a kept one did not restore. The receipt now names the language its run said its items in, and the page marks why each file was not restored with it. A peer's receipt keeps no words of its own: it keeps facts, and what is wrong with one is said when it is listed, in the language of the request that lists it.

**Decision.**

- **A restore's receipt names the language its run said its items in** (receipt schema 14, contract 1.120). A run says each item's detail, and what it read around, as it works. So the receipt names that language once, as `Domain/SaidLanguage` names it. Every receipt a run keeps names it: one for each root, the merged receipt that answers for them all, and one for a run that wrote nothing. The command line, listing a state folder for itself, describes each receipt as the service does, its language included.
- **An item's earlier version is the backup's.** It says what the backup said of the file when it was taken, in the language that backup was said in. The receipt's language does not name it, and the page does not show it.
- **An answer the service works out on a lane is said in its caller's language.** The service works out on its lanes a restore, a verification, a check, a rescan, a job's changes and failures, retention and a snapshot's deletion. A lane started with the service, so these answers were said in the service's culture, against §2. A lane now takes the language of the request whose answer it works out. A job the service runs for itself, a backup among them, is still said in the service's culture.
- **The page marks why each file was not restored** with the receipt's language, where that is not its words' language. The rest of the line is the page's words. A receipt that names no language, kept before schema 14 or listed by a service before 1.120, is marked as of a language not known.

**Consequences.**

- A receipt kept before names no language, so what it says of its files is marked as of a language not known.
- A platform's message in a detail is said in the platform's own language, and it is marked with the rest of the detail. It was the platform's to say before ([ADR-0237](0237-the-consoles-words-reach-the-browser-in-its-language.md)), and the receipt cannot tell it apart.
- The command line shows a kept receipt as before, because a terminal has no mark for a language.
- A direct restore names the language of the command line's culture, the one it said its items in.

**What holds it.**

- `Repository.Tests/EndToEnd/RestoreReceiptLanguageTests` checks what a run keeps:
  - a receipt names the language its items are said in: the pseudo culture, and English for a regional English and for a culture the build has no words for;
  - a run that wrote nothing names it too;
  - a receipt keeps it on disk and reads it back, and one kept before schema 14 names none and writes none.
- `Repository.Tests/EndToEnd/RestoreOriginalLocationTests`: each root's receipt, and the merged one, name the language their run said them in.
- `Hosts.Tests/RestoreReceiptFilesServiceTests`: a restore asked of the service in the pseudo culture keeps a receipt naming it, whatever language the receipt is then listed in.
- `Hosts.Tests/RestoreReceiptsServiceTests`: the command line's listing of a state folder is the service's answer, field for field, the language among them.
- `Hosts.Tests/RequestLanguageServiceTests`: a refusal worked out on either lane reaches a caller in the pseudo culture in it, and one naming none in the service's own.
- `Api.Tests/ContractAdditiveFieldsTests`: the field's wire name, with no language read from a pre-1.120 frame.
- `Web.DomTests/LettingGoPseudoLocalisedDomTests` checks what a kept restore did not restore, in a pseudo-localised browser and an English one. Each reason is marked with its receipt's language, or as of a language not known where the receipt names none. A reason in the page's words' language is not marked, whatever the case of its name.
- **The red** was the build, against a receipt with no language. Then the service's test failed: its restore was said in English to a caller reading the pseudo culture, because the lane that worked it out had started with the service. Then the page drew no marked reason.
- Sixteen mutants each put back a fault, and every one failed a test:
  - either receipt keeping no language, the culture's own name kept, none written as null, and the schema left at 13;
  - the merged roots dropping it, the service's or the command line's description dropping it, and the contract not bumped;
  - either lane keeping the service's culture;
  - the page leaving a reason unmarked, marking the whole line, marking with its words' language always, comparing a language's case, and taking a marked line as text.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted (partly built) | Decides [ADR-0237](0237-the-consoles-words-reach-the-browser-in-its-language.md) §5. A request frame names its caller's language (contract 1.117). The service answers it in that language where it is one the machine knows or the pseudo-localised culture, and in its own otherwise. The console's host answers a browser in the language its page is given. Built: §1 to §3, held by `Api.Tests/RequestLanguageTests`, `Hosts.Tests/RequestLanguageServiceTests` and `Web.Tests/ConsoleLanguageTests`; 15 of 15 mutants killed. |
| 2026-12 | Accepted (partly built) | [Amendment 1](#amendment-1-2026-12--an-answer-marked-as-the-words-language): §4 built. The page marks a toast wholly made of the service's or the console's host's answer as its words' language, from a service at 1.117; one from an older service marks only its count and its Dismiss. The host's own words take the service's rule. Held by `Web.DomTests/ViewActionsPseudoLocalisedDomTests`, `Web.DomTests/ConnectionPseudoLocalisedDomTests`, `Web.DomTests/GatesPseudoLocalisedDomTests`, `Web.DomTests/CeremoniesPseudoLocalisedDomTests` and `Web.DomTests/RestoreReviewPseudoLocalisedDomTests`; 13 of 13 mutants killed |
| 2026-12 | Accepted (partly built) | [Amendment 2](#amendment-2-2026-12--a-notice-keeps-the-language-it-was-said-in): §5 decided, and built for a notice. Each word the service keeps keeps the language it was said in, and the service names none of its own. A notice keeps the language of its message's words (contract 1.118), and the page marks the message with it, or as of a language not known where it says none. Held by `Domain.Tests/SaidLanguageTests`, `Application.Tests/NoticeStoreTests`, `Hosts.Tests/NoticeCommandTests`, `Api.Tests/ContractAdditiveFieldsTests` and `Web.DomTests/NoticesPseudoLocalisedDomTests`; 16 of 17 mutants killed, the survivor not told apart until a regional translation |
| 2026-12 | Accepted (partly built) | [Amendment 3](#amendment-3-2026-12--a-jobs-detail-keeps-the-language-it-was-said-in): §5 built for a job's detail. A job keeps the language of its detail's words (contract 1.119), a transition that says nothing keeping both, and the page marks the detail in the history, on a paused card and in a run's report, or as of a language not known where it says none. A resumed run's row says so in a word. Held by `Application.Tests/JobDetailLanguageTests`, `Hosts.Tests/JobsVerbServiceTests`, `Hosts.Tests/PreemptionTests`, `Api.Tests/ContractAdditiveFieldsTests`, `Web.DomTests/JobsPseudoLocalisedDomTests` and `Web.DomTests/JobDialogPseudoLocalisedDomTests`; 16 of 16 mutants killed |
| 2026-12 | Accepted (partly built) | [Amendment 4](#amendment-4-2026-12--a-kept-restore-receipt-keeps-the-language-its-run-said-its-items-in): §5 built for a kept restore receipt. A receipt names the language its run said its items in (receipt schema 14, contract 1.120), and the page marks why each file was not restored with it, or as of a language not known where it names none. An answer the service works out on a lane is said in its caller's language. Held by `Repository.Tests/EndToEnd/RestoreReceiptLanguageTests`, `Repository.Tests/EndToEnd/RestoreOriginalLocationTests`, `Hosts.Tests/RestoreReceiptFilesServiceTests`, `Hosts.Tests/RestoreReceiptsServiceTests`, `Hosts.Tests/RequestLanguageServiceTests`, `Api.Tests/ContractAdditiveFieldsTests` and `Web.DomTests/LettingGoPseudoLocalisedDomTests`; 16 of 16 mutants killed |
