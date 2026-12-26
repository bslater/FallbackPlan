# ADR-0238 — A request is answered in the language its caller reads

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:** NFR-UX-002 (user-facing strings externalised for localisation), NFR-UX-001 (the language of the page and of its parts, WCAG 3.1.1 and 3.1.2)
**Related:** [ADR-0237](0237-the-consoles-words-reach-the-browser-in-its-language.md) (§5, which this decides, and §4, the page taking its words' language), [ADR-0031](0031-exception-messages-are-resources.md) (every message a resource; [Amendment 98](0031-exception-messages-are-resources.md#amendment-98-2026-12--the-pseudo-localised-run)'s pseudo-localised build), [ADR-0028](0028-service-boundary-and-deployment-topologies.md) (the command contract and its frames), [ADR-0036 Amendment 57](0036-local-web-console.md#amendment-57-2026-12--a-part-said-in-another-language-says-so) (the language of a page's parts)

**Built:** §1 to §3. A request frame names its caller's language (contract 1.117), and the service answers each request under it, through `Api/Transport/RequestLanguage`. The console's host takes each browser request's language from `Accept-Language` as it chooses the page's words. §4, by [Amendment 1](#amendment-1-2026-12--an-answer-marked-as-the-words-language): the page marks a toast wholly made of an answer as its words' language, from a service at 1.117. §5, for a notice, by [Amendment 2](#amendment-2-2026-12--a-notice-keeps-the-language-it-was-said-in): a notice keeps the language its message was said in (contract 1.118), and the page marks the message with it. §5, for a job's detail, by [Amendment 3](#amendment-3-2026-12--a-jobs-detail-keeps-the-language-it-was-said-in): a job keeps the language its detail was said in (contract 1.119), and the page marks the detail with it. §5, for a receipt, by [Amendment 4](#amendment-4-2026-12--a-kept-restore-receipt-keeps-the-language-its-run-said-its-items-in): a kept restore receipt names the language its run said its items in (receipt schema 14, contract 1.120), and the page marks why each file was not restored with it. §5, for what a snapshot keeps, by [Amendment 5](#amendment-5-2026-12--what-a-snapshot-keeps-is-marked-as-of-a-language-not-known): what a backup kept in its snapshot names no language, and the page marks it as of a language not known; what a restore says around it is told apart (contract 1.121). §5, for the log, by [Amendment 6](#amendment-6-2026-12--a-log-records-words-are-marked-as-said-in-english-and-what-fills-them-as-of-a-language-not-known): a log record says its template's words apart from what fills them (contract 1.122), and the page marks the words as said in English, and what fills them and an exception's message as of a language not known. §5, for a destination's ledger, by [Amendment 7](#amendment-7-2026-12--a-destinations-ledger-keeps-the-language-its-words-were-said-in): the ledger keeps the language why a pair's last sync did not succeed and what its last drill could not do were said in (ledger schema 18, contract 1.123), and the page marks a row's detail and its drill's words with it. §5, for a set's warnings, by [Amendment 8](#amendment-8-2026-12--a-sets-warnings-say-the-words-they-quote-apart-from-their-own): a set's warnings are said in their parts (contract 1.124), the service's words in the request's language and a destination's detail they quote in its own, and the page marks each part with it. §5, for an answer's lines, by [Amendment 9](#amendment-9-2026-12--a-syncs-answer-and-a-reports-lines-say-the-ledgers-words-apart-from-their-own): the lines of a sync's, a retention pass's and a deletion's answer are said in their parts (contract 1.125), and the page marks why a pair did not sync or converge with the language its ledger kept it in. Every item in [What remains](#what-remains) is done, and ADR-0237 §4's last step is taken: the page is declared in its words' language ([ADR-0237 Amendment 26](0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-26-2026-12--the-page-is-declared-in-its-words-language)).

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

> **Amended 2026-12** ([ADR-0237 Amendment 26](0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-26-2026-12--the-page-is-declared-in-its-words-language)): the page is declared in its words' language, so such a toast carries no mark. One from an older service is marked as of a language not known, and its count with the words' language.

### 5. What was said before is marked with the language it was said in

Not built. A notice, a job's lines and a receipt were said when they were made, in the service's culture. The service will say which language that is, and the page will mark those parts with it.

> **Decided 2026-12** ([Amendment 2](#amendment-2-2026-12--a-notice-keeps-the-language-it-was-said-in)): each word kept keeps the language it was said in, and the service names none of its own. Since §2, a notice raised while answering a request is in that request's language. Built for a notice; a job's lines and a receipt remain.

> **2026-12** ([Amendment 3](#amendment-3-2026-12--a-jobs-detail-keeps-the-language-it-was-said-in)): built for a job's detail, the only line a job keeps. A receipt remains.

> **2026-12** ([Amendment 4](#amendment-4-2026-12--a-kept-restore-receipt-keeps-the-language-its-run-said-its-items-in)): built for a kept restore receipt, the one receipt that keeps words of its own. A peer's receipt keeps facts, and what is wrong with one is said when it is listed. What a backup kept in its snapshot, a failure's detail among it, says no language yet.

> **2026-12** ([Amendment 5](#amendment-5-2026-12--what-a-snapshot-keeps-is-marked-as-of-a-language-not-known)): built for what a snapshot keeps. The snapshot names no language for its words, so the page marks them as of a language not known, and the words a restore says around them are told apart. The log's records remain.

> **2026-12** ([Amendment 6](#amendment-6-2026-12--a-log-records-words-are-marked-as-said-in-english-and-what-fills-them-as-of-a-language-not-known)): built for the log's records. A record's template is said in English, and the page marks it so; what fills its holes, and the message of the exception it carries, are marked as of a language not known. What a destination's ledger keeps of its last sync and its last drill remains.

> **2026-12** ([Amendment 7](#amendment-7-2026-12--a-destinations-ledger-keeps-the-language-its-words-were-said-in)): built for what a destination's ledger keeps of its last sync and its last drill, and for the reason the service gives a row as the status is read. The service's own sentences that quote the ledger's words remain: a set's warnings, and what it answers a sync asked of a pair.

> **2026-12** ([Amendment 8](#amendment-8-2026-12--a-sets-warnings-say-the-words-they-quote-apart-from-their-own)): built for a set's warnings, which say the words they quote apart from their own. What the service answers a sync asked of a pair, and what a deletion says of a pair it did not converge, remain.

> **2026-12** ([Amendment 9](#amendment-9-2026-12--a-syncs-answer-and-a-reports-lines-say-the-ledgers-words-apart-from-their-own)): built for the lines of a sync's, a retention pass's and a deletion's answer, which say the ledger's words they quote apart from their own. Nothing this section names remains.

ADR-0237 §4's last step, the page taking its words' language, waits on this: only then is every part not in the page's language marked.

> **Taken 2026-12** ([ADR-0237 Amendment 26](0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-26-2026-12--the-page-is-declared-in-its-words-language)).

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

   > **2026-12:** done for what a snapshot keeps ([Amendment 5](#amendment-5-2026-12--what-a-snapshot-keeps-is-marked-as-of-a-language-not-known)). The log's records remain.

   > **2026-12:** done for the log's records ([Amendment 6](#amendment-6-2026-12--a-log-records-words-are-marked-as-said-in-english-and-what-fills-them-as-of-a-language-not-known)). What a destination's ledger keeps remains.

   > **2026-12:** done for what a destination's ledger keeps ([Amendment 7](#amendment-7-2026-12--a-destinations-ledger-keeps-the-language-its-words-were-said-in)), and for a set's warnings that quote it ([Amendment 8](#amendment-8-2026-12--a-sets-warnings-say-the-words-they-quote-apart-from-their-own)). What a sync's answer and a deletion's report quote of it remains.

   > **2026-12:** done for what a sync's answer and a report's lines quote of it ([Amendment 9](#amendment-9-2026-12--a-syncs-answer-and-a-reports-lines-say-the-ledgers-words-apart-from-their-own)). Step 3 is done; ADR-0237 §4's last step remains, in that record.

> **2026-12:** step 1 done. Fifteen mutants each put back a fault, and every one failed a test:
> - either client naming no language, or the local one naming its formats' culture;
> - the service ignoring the language, setting its formats' culture, or holding the language for the connection;
> - the service taking any culture the runtime makes, a name only in its own case, no pseudo culture, or the invariant culture, and the invariant culture named;
> - the language left off the wire;
> - the console's host answering in its own culture, in English, or in the first language named.

## What remains

- §5 for what a backup keeps in its snapshot: a failure's detail, which a job's failures and a restore plan's earlier versions show. It was said when the backup ran, and the snapshot keeps no language for it. Then ADR-0237 §4's last step.

  > **Done 2026-12** ([Amendment 5](#amendment-5-2026-12--what-a-snapshot-keeps-is-marked-as-of-a-language-not-known)): marked as of a language not known.

- §5 for the log. A record the Diagnostics view shows is said in English, because a log's words are set aside from the resources ([ADR-0031 Amendment 37](0031-exception-messages-are-resources.md#amendment-37-2026-12--what-a-target-refuses-for-a-fifo-a-junction-or-compression-is-resources-and-a-fail-fast-message-is-set-aside)). The exception it carries is said in the language of whatever raised it. The page marks neither. Then ADR-0237 §4's last step.

  > **Done 2026-12** ([Amendment 6](#amendment-6-2026-12--a-log-records-words-are-marked-as-said-in-english-and-what-fills-them-as-of-a-language-not-known)): the template's words marked as said in English, and what fills them and the exception's message as of a language not known.

- §5 for what a destination's ledger keeps: why its last sync failed, which a set's destination row shows as its detail, and why its last restore drill failed. Both were said when that pass ran, in the service's culture, and the ledger keeps no language for them. A row's detail is also said by the service when the status is read, in the request's language, where the ledger's words do not stand, so the page cannot tell which it is shown. Found while building [Amendment 6](#amendment-6-2026-12--a-log-records-words-are-marked-as-said-in-english-and-what-fills-them-as-of-a-language-not-known). Then ADR-0237 §4's last step.

  > **Done 2026-12** ([Amendment 7](#amendment-7-2026-12--a-destinations-ledger-keeps-the-language-its-words-were-said-in)): the ledger keeps the language its words were said in, and a row says which it shows. The page marks each with it.

- §5 for the service's sentences that quote what a destination's ledger keeps. A set's warnings say why a pair is behind, unreachable or failing, in the request's language, and quote the ledger's words, which may be in another. What the service answers a sync asked of a pair, what a fan-out reports and the diagnostic bundle's summary quote them the same way. The page draws each such sentence in its words' language, the quoted words unmarked among it. Found while building [Amendment 7](#amendment-7-2026-12--a-destinations-ledger-keeps-the-language-its-words-were-said-in). Then ADR-0237 §4's last step.

  > **Done 2026-12** ([Amendment 8](#amendment-8-2026-12--a-sets-warnings-say-the-words-they-quote-apart-from-their-own)) for a set's warnings, which say their parts apart. The diagnostic bundle's summary is plain text and has no mark to give, so it quotes them as before. A sync's answer and a fan-out's report remain, in the next item.

- §5 for what the service answers a sync asked of a pair, and what a deletion says of a pair it did not converge. The sync verb's answer says why the pair is unreachable, failing or not served, quoting the ledger's words; a deletion's report says a peer or a local destination did not converge, quoting them too. Each is one line in the request's language, and the page draws it in its words' language. Found while building [Amendment 8](#amendment-8-2026-12--a-sets-warnings-say-the-words-they-quote-apart-from-their-own). Then ADR-0237 §4's last step.

  > **Done 2026-12** ([Amendment 9](#amendment-9-2026-12--a-syncs-answer-and-a-reports-lines-say-the-ledgers-words-apart-from-their-own)): each line of a sync's, a retention pass's and a deletion's answer is said in its parts, and the page marks each. A granted retention pass reports a peer it converged or did not in the same lines, so its report is said so too.

## Amendment 1 (2026-12) — an answer marked as the words' language

§4 is built. A toast wholly made of what the service or the console's host answered is marked as the words' language, where the service answers in it.

**Decision.**

- **A service at 1.117 answers in the words' language.** The page reads the contract the service last described itself at. A service at 1.117 answers each request in the language the console's host names, which is the language of the page's words (§3). An older service answers in its own culture.
- **A toast wholly an answer is marked whole from such a service**, as one said from the words is, and nothing inside it marks itself. From an older service it marks only what the page says of every toast, its count and its Dismiss, as before ([ADR-0237 Amendment 12](0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-12-2026-12--a-sets-save-and-the-toasts-and-reports-it-raises)).

  > **Amended 2026-12** ([ADR-0237 Amendment 26](0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-26-2026-12--the-page-is-declared-in-its-words-language)): the page is declared in its words' language, so a toast from a service at 1.117 carries no mark. One wholly an older service's answer, or the host's beside one, is marked as of a language not known. Its count is marked with the words' language, and its Dismiss is unmarked.
- **So is an error the page makes from the host's answer**, where the page shows the answer's message alone: the host unable to reach the service or failing, and a restore plan it would not keep or hold. An error the page says from the words is marked as before, and one the page raises itself, a request it gave up for a newer one, is never shown.
- **The host's own words take the service's rule.** The host passes the service's refusal on as its own message, and the page cannot tell one from the other. The host speaks the page's language whatever the service's contract, so beside an older service the host's own words go unmarked though they are in the words' language.

**Consequences.**

- A part said from the words with an answer in a hole, such as a view, a dialog or a report, is marked as before, and the answer takes its mark. From an older service that answer is in the service's culture under a mark that is not its own, until the service names its language (§5).
- The mark holds only where a language's words cover every message the service says. A message a translation lacks is said in English, under the words' mark. The pseudo-localised build gives every message a form.

**What holds it.**

- `Web.DomTests/ViewActionsPseudoLocalisedDomTests` describes a service at this build's contract, sets a log level twice, and reads the toast marked whole, with nothing inside it marked. `AnOlderServicesAnswer_MarksOnlyItsToastsDismissAndCount` describes one at 1.116 and reads the same toast unmarked, its Dismiss and its count marked.

  > **Amended 2026-12** ([ADR-0237 Amendment 26](0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-26-2026-12--the-page-is-declared-in-its-words-language)): the test is now `AnOlderServicesAnswer_IsMarkedAsOfALanguageNotKnown_ItsCountInTheWords`. In a browser asking for `qps-ploc` and in one naming no language, it reads the toast's text marked as of a language not known, its count marked with the words' language, and its Dismiss unmarked.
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

## Amendment 5 (2026-12) — what a snapshot keeps is marked as of a language not known

§5 is built for what a snapshot keeps. A backup keeps in its snapshot what it could not capture, and why, and a restore names the files it can only restore as an earlier version, with what the backup said of each. The snapshot names no language for those words. The page now marks them as of a language not known, and tells them apart from the words a restore says around them.

**Decision.**

- **What a snapshot keeps names no language, and none is added.** A failure's words are kept in the snapshot's error manifest. They were said when the backup ran, in the service's culture (§2), and a backup the service runs for itself is said in that culture still ([Amendment 4](#amendment-4-2026-12--a-kept-restore-receipt-keeps-the-language-its-run-said-its-items-in)). A failure's keys are closed, and a key is a format change ([ADR-0197](0197-format-7-a-failure-says-what-stands-in-its-place.md)). A key naming the language would also leave every snapshot already kept naming none. So the service names none for them, and claims none.
- **The page marks the backup's words as of a language not known.** It marks why each file a job could not capture was not captured, in the job's report of its failures. It marks what the backup said of each file restored as an earlier version, in a restore's plan and in its run's result. The reason a failure is given is a token, such as `not-found`, shown as the service sent it.
- **The words a restore says around them are told apart** (contract 1.121). A file below a folder kept from before was named with the restore's words, “its folder … :”, around the backup's. Those are said in the request's language, and the page could not tell the two apart. An earlier version's description gains `said`, the backup's words as the snapshot keeps them, and `folder`, the folder they were said of, null where they are the file's own. The page says the folder's words itself, from its own (`Rst_EarlierFolder`), and marks only the backup's. A run's result gains `earlier_versions_listed`, up to twenty of the files it restored as an earlier version, each described so, where its sample held whole lines.
- **From a service before 1.121** a plan's description and a result's sample say the two as one. The page marks the whole of each as of a language not known.

**Consequences.**

- The page's words go from 1 579 to 1 580.
- A platform's message in a failure's detail is said in the platform's language, and it is marked with the rest of the detail, as a receipt's is ([Amendment 4](#amendment-4-2026-12--a-kept-restore-receipt-keeps-the-language-its-run-said-its-items-in)).
- A restore receipt's item names its earlier version as the backup said it, and the page still does not show it.
- The command line prints a plan and a result as before, because a terminal has no mark for a language. A plan it exports carries `said` and `folder`.

**What holds it.**

- `Repository.Tests/EndToEnd/OnlineOnlyCaptureTests`: a file's earlier version keeps the backup's words as its own, naming no folder. Each file below a folder kept from before keeps the folder's words apart from the line that names it, and the folder.
- `Hosts.Tests/EarlierVersionPlanTests` checks the service's plan and run:
  - the plan describes each file with the backup's words, and the folder where they are a folder's;
  - asked in the pseudo culture, it says the restore's words in it around the backup's as kept;
  - a run lists each file it restored as an earlier version so, below a folder kept from before and not.
- `Cli.Tests/RestorePlanCommandTests`: the direct-mode plan carries the same, and its export writes them.
- `Api.Tests/ContractAdditiveFieldsTests`: the fields' wire names, with none read from a pre-1.121 frame.
- `Web.DomTests/RestoreReviewPseudoLocalisedDomTests` checks the restore wizard in a pseudo-localised browser and an English one:
  - a plan and a result each mark the backup's words of a file and of a folder as of a language not known, and nothing else;
  - a result from a service before 1.121 marks the whole of its line.
- `Web.DomTests/JobDialogPseudoLocalisedDomTests`: a job's report of its failures marks why each file was not captured, and nothing else.
- **The red** was the build, against a description with no words apart and a result with no list. Then the page drew none of the backup's words marked.
- Sixteen mutants each put back a fault, and every one failed a test:
  - a folder keeping no words of its own, naming no folder, or a file keeping none;
  - the service's or the command line's plan dropping them, and the contract not bumped;
  - a run listing none, listing them without the backup's words, or finding no file by its path;
  - the page leaving the backup's words unmarked, marking a folder's line whole, or dropping the folder's word;
  - a result ignoring what it lists, or an older result's sample left unmarked;
  - a failure's detail left unmarked, or its whole line marked.

## Amendment 6 (2026-12) — a log record's words are marked as said in English, and what fills them as of a language not known

§5 is built for the log. The Diagnostics view shows the service's recent records. Each is a template the code wrote, its holes filled with what it logged, and perhaps an exception. The page now marks a record's template as said in English, and what fills it and the exception's message as of a language not known.

**Decision.**

- **A record's template is said in English.** A log's words are set aside from the resources ([ADR-0031 Amendment 37](0031-exception-messages-are-resources.md#amendment-37-2026-12--what-a-target-refuses-for-a-fifo-a-junction-or-compression-is-resources-and-a-fail-fast-message-is-set-aside)), and written in English. Only the product's code logs through the service's factory, so no record's template is anybody else's words. The service names their language, `en`.
- **What fills a hole names no language.** It is a value: a path, a count, an address, or a string that may be anybody's words. The platform's reason a folder could not be listed is one. `(withheld)`, written for a paired console in a value's place, stands among the values and is marked with them, as `(null)` is.
- **An exception's message names no language.** It is said in the language of whatever raised it: the platform, under the service's culture, or a library in its own. Its type is the code's name, and is left unmarked, as a record's category is.
- **A record says its parts** (contract 1.122). A record read from the log gains `parts`: its message as its template's words and what fills each hole, in order, each rendered under the same rule as the message, with the language it names. Joined, they are the message without its exception. A paired console's parts withhold what its message withholds.
- **The page draws a record's message from its parts.** The template's words are marked as said in English, where the page's words are not English. What fills them is marked as of a language not known. The exception's message, on the line below, is marked so too. A record's message from the service ends with its exception, and the page showed the exception again below it. Drawn from its parts, the exception is shown once.
- **From a service before 1.122** a record says no parts. The page marks the whole of its message as of a language not known.

**Consequences.**

- The page's words are unchanged, at 1 580.
- A hole no value fills is left among the template's words as written, as the message leaves it.
- The command line prints a record as before, because a terminal has no mark for a language. So does the diagnostic bundle's log.
- What a destination's ledger keeps of its last sync and its last drill is said without a language too, and the page shows it unmarked. Found here, it is left in [What remains](#what-remains).

**What holds it.**

- `Diagnostics.Tests/LogRecordPartsTests` checks the renderer:
  - a record's parts are its template's words in English and each value in no language;
  - joined, with its exception, they are its message in every mode;
  - redacted, they withhold what the message withholds;
  - a hole no value fills is the template's as written, and a brace never closed the same;
  - a record logged without a template is one part of no language.
- `Hosts.Tests/DiagnosticsCommandTests`: the service says a record's parts, whole to a local caller and withheld to a paired console, each as its message is rendered.
- `Api.Tests/ContractAdditiveFieldsTests`: the field's wire names, with none read from a pre-1.122 frame.
- `Web.Tests/DiagnosticsRelayTests`: the console's host relays the parts.
- `Web.DomTests/DiagnosticsPseudoLocalisedDomTests` checks the Diagnostics view in a pseudo-localised browser and an English one:
  - a record's template is marked as said in English where the page's words are not English;
  - what fills it and its exception's message are marked as of a language not known;
  - a record from a service before 1.122 is marked whole;
  - a record's exception is shown once.
- **The red** was the build, against a renderer that said no parts and a record with none.
- Nineteen mutants each put back a fault, and every one failed a test:
  - the template's words naming another language, or the words before a hole naming none;
  - what fills a hole named English, or rendered whole whoever asks;
  - a hole no value fills dropped, the template's end dropped, or parts in one language not joined;
  - a record without a template named English, or the message's own end dropped;
  - the service sending no parts, rendering them whole whoever asks, or naming no language, and the contract not bumped;
  - the page ignoring the parts, leaving an older record unmarked, marking every part as of a language not known, or leaving the parts unmarked;
  - an exception's message left unmarked, or marked with its type.

## Amendment 7 (2026-12) — a destination's ledger keeps the language its words were said in

§5 is built for what a destination's ledger keeps. A set's destination row shows why the pair's last sync did not succeed as its detail, and why its last restore drill failed, or what it could not prove, on its drill line. Both were said when that pass ran, and the ledger kept no language for them. A row's detail is also said by the service when the status is read, where the ledger's words do not stand. The page could not tell which it was shown.

**Decision.**

- **The ledger keeps the language its words were said in** (ledger schema 18). A row gains `last_error_language` beside `last_error`, and `drill_language` beside `drill_failure` and `drill_limit`. A drill says its failure or its limit under one culture, so one language serves both. Each is the said language of the culture the pass ran under, kept when its words are written and cleared when they are.
- **What says nothing keeps both.** A verification, a sweep, a record of damage, a sync's words and a drill's are kept apart, so a drill keeps a sync's language and a sync a drill's. A success clears a sync's words and their language, unless damage holds it, whose words it says.
- **A row's detail names the language it is said in** (contract 1.123). The row gains `detail_language`: the ledger's where its words stand, and the request's where the service says why as the status is read — awaiting the first backup, never synced, owed a seed, catching up, or no longer declared. It gains `drill_language` from the ledger as it was kept.
- **The page marks them.** A row's detail is marked with its language where that is not the page's words'. So is the drill's failure or limit, inside the sentence the page says it in, which is the page's own.
- **A row kept before schema 18 names no language**, and none is written for it. The page marks its words as of a language not known, as it does every row from a service before 1.123.

**Consequences.**

- The page's words are unchanged, at 1 580.
- The words a pass quotes from the platform or a library are kept with the pass's language, as a job's detail is ([Amendment 3](#amendment-3-2026-12--a-jobs-detail-keeps-the-language-it-was-said-in)). Such words name no culture of their own, and the pass's is the one they were asked for in.
- The command line prints a row as before, because a terminal has no mark for a language.
- The service's own sentences that quote the ledger's words are said in the request's language, and the quoted words in theirs. Nothing tells the two apart yet. Found here, it is left in [What remains](#what-remains).

**What holds it.**

- `Application.Tests/DestinationWordsLanguageTests` checks the ledger and the row:
  - a failure, a pair held behind and a pair held for damage keep the language of the culture they ran under, and a success clears it with the words;
  - a success held by damage says why in its own culture's language;
  - a drill's failure, its limit and an incomplete drill keep theirs, and a clean drill keeps none;
  - what says nothing keeps the words and their language, and a sync and a drill keep each other's;
  - a schema-17 row names none, none is written for it, and a language survives a restart;
  - a row's detail is in the ledger's language where its words stand, an owed seed's among them;
  - a row's detail said as the status is read is in the reader's language, and a healthy row names none.
- `Hosts.Tests/RecoveryDrillTests`: the service says the language a row's detail and its drill were said in, whichever language the status is read in, and a reason said as it is read in the reader's.
- `Api.Tests/ContractAdditiveFieldsTests`: the fields' wire names, with none read from a pre-1.123 frame.
- `Web.Tests/ConsoleDestinationCardTests`: the drill's words still go through the escape, inside the span that marks them.
- `Web.DomTests/DestinationRowPseudoLocalisedDomTests` checks the row in an English browser and a pseudo-localised one:
  - a detail and a drill's words said in another language are marked with it, and those in the page's words' language are not;
  - a sync and a drill said in different languages are each marked with their own;
  - a row from a service before 1.123 is marked as of a language not known.
- **The red** was the build, against a ledger row, a row's input and a descriptor that named no language.
- Twenty-nine mutants each put back a fault, and every one failed a test:
  - a failure, a pair held behind, a pair held for damage or an incomplete drill keeping no language;
  - a success keeping a language with no words, or one held by damage keeping none;
  - a clean drill keeping a language, or a drill's limit keeping none;
  - the schema not bumped, or an absent language written as null;
  - a row's detail said in the reader's language whatever the ledger kept, or not passed on;
  - awaiting the first backup, never synced, an owed seed, catching up or a destination no longer declared saying no language of its own;
  - an owed seed taking over the language of the ledger's words;
  - the service sending no detail language or no drill language, and the contract not bumped;
  - the row's detail or the drill's words left unmarked, or each marked with the other's language;
  - an older service's detail or drill taken as the page's words;
  - a drill's failure or its limit said without its mark.

## Amendment 8 (2026-12) — a set's warnings say the words they quote apart from their own

§5 is built for a set's warnings. A warning is said as the status is read, in the request's language. One saying why a destination is behind, unreachable, failing or not served quotes the destination's detail, which keeps the language it was said in ([Amendment 7](#amendment-7-2026-12--a-destinations-ledger-keeps-the-language-its-words-were-said-in)). The page drew the whole warning in its words' language, the quoted words unmarked among it.

**Decision.**

- **A warning is said in its parts** (contract 1.124). A set's status gains `warning_parts`: each warning, in the order of `warnings`, as its pieces, each a `text` with the `language` it is said in. Joined, a warning's parts are the warning, which `warnings` still carries.
- **A sentence that quotes is parted where the quote stands.** The service says the sentence with a noncharacter in the quote's place and parts it there: the words before and after in the request's language, the quote in the language the detail was kept with. No part is empty. A sentence quoting nothing is one part, in the request's language.
- **A sentence that cannot be parted is one part of no language.** One that says the quote's place other than once, as a translation dropping it would, is not parted, since no one language is true of all of it.
- **The page marks each part** with its language where that is not the page's words'. A warning from a service before 1.124 is marked whole as of a language not known.

**Consequences.**

- The page's words are unchanged, at 1 580, and so are the service's.
- The page draws a warning's parts and a log record's ([Amendment 6](#amendment-6-2026-12--a-log-records-words-are-marked-as-said-in-english-and-what-fills-them-as-of-a-language-not-known)) the same way.
- The command line and the diagnostic bundle print a warning as before. Plain text has no mark for a language, so each prints the joined warning.
- The sync verb's answer and a deletion's report still quote a ledger's words in one line. Found here, they are left in [What remains](#what-remains).

**What holds it.**

- `Domain.Tests/SaidPartTests` checks the parting:
  - a sentence quoting words is its own words around them, each in its language, and joined is the sentence;
  - words quoted at either end, or nothing quoted, leave no empty part, and words kept with no language name none;
  - a sentence that drops its quote, or says it twice, is one part of no language;
  - a sentence quoting nothing is one part, in the language words said now are in.
- `Application.Tests/SetWarningsLanguageTests` checks the deriver:
  - a warning quoting a destination's detail, behind, unreachable, failing or not served, says it apart in the language it was kept in;
  - each warning's parts joined are the warning, and one quoting nothing is one part in the request's language;
  - a detail kept with no language is quoted with none;
  - the set's own warnings, before any destination is read, are said in parts.
- `Hosts.Tests/RecoveryDrillTests`: the service says the words a warning quotes apart from its own, in the language they were kept in, whichever language the status is read in.
- `Api.Tests/ContractAdditiveFieldsTests`: the field's wire names, with none read from a pre-1.124 frame.
- `Web.DomTests/DestinationRowPseudoLocalisedDomTests` checks a set's warnings in an English browser and a pseudo-localised one:
  - a quote said in another language is marked with it, and the warning's own words are not;
  - a warning wholly in the page's words' language carries no mark, and one quoting nothing is one part;
  - a warning from a service before 1.124 is marked whole as of a language not known.
- **The red** was the build, against a part and a set's status that did not exist.
- Twenty-eight mutants each put back a fault, and every one failed a test:
  - a whole sentence saying no language, or the quote taking the sentence's;
  - the words before or after the quote saying no language;
  - an empty part kept before or after the quote, or an empty quote kept;
  - a quote said twice parted at its first, or a sentence not parted said in the sentence's language;
  - joined parts dropping one;
  - a quoted detail taking the request's language, in the deriver and at the service;
  - a destination behind, unreachable, failing or not served said whole, or one not served quoted in the request's language;
  - a warning not its parts joined, the parts not sent, or the set's own first warning not said in parts;
  - a warning quoting nothing saying no language, and the contract not bumped;
  - a warning drawn as before, or its parts or a log record's drawn unmarked;
  - every part marked, the page's language too;
  - an older service's warning taken as the page's words;
  - the first warning's parts drawn for each.

## Amendment 9 (2026-12) — a sync's answer and a report's lines say the ledger's words apart from their own

§5 is built for an answer's lines. A sync's answer says where each pair stands after its sync, and one that is unreachable, failing or not served quotes why, as the pair's ledger kept it. A deletion's report, and a granted retention pass's, say whether each destination converged, and one that did not quotes why, as its ledger row kept it. The ledger keeps the language those words were said in ([Amendment 7](#amendment-7-2026-12--a-destinations-ledger-keeps-the-language-its-words-were-said-in)), but each answer said a line as one string, and the page drew each line in its words' language, the quote unmarked among it.

**Decision.**

- **A line is said in its parts** (contract 1.125). `SyncResult`, `RetentionResult` and `DeleteSnapshotsResult` each gain `line_parts`: each line, in the order of `lines`, as its pieces, each a `text` with the `language` it is said in. Joined, a line's parts are the line, which `lines` still carries.
- **A line that quotes is parted where the quote stands**, as a warning is ([Amendment 8](#amendment-8-2026-12--a-sets-warnings-say-the-words-they-quote-apart-from-their-own)): the service's words in the request's language, the ledger's words in the language they were kept with.
- **A state with no words of its own is quoted by its name**, of no language. A destination that did not converge and whose ledger kept no words says the row's state, which is the code's name for it and no language's. A destination with no row is said whole, as is one that converged.
- **A sentence that says another within it is parted around it.** A granted run's line names the set before the destination's line, so the set's name is a part of its own and the destination's line keeps its parts. `Domain/SaidPart` says such a sentence the way it says a quote, which is now the case of one part within.
- **The page draws each line from its parts.** A sync's report, a retention pass's dry run and its apply, a deletion's preview and its report mark each part with its language where that is not the page's words'. A line from a service before 1.125 is marked whole as of a language not known.

**Consequences.**

- The page's words are unchanged, at 1 580, and so are the service's.
- The page draws an answer's line, a warning and a log record by one helper.
- The console's host relays a retention pass's and a deletion's parts beside their lines.
- The command line and the service's own console print the joined lines as before: plain text has no mark for a language.
- Every item in [What remains](#what-remains) is done, and §5 with them. ADR-0237 §4's last step, the page taking its words' language, can be taken.

**What holds it.**

- `Domain.Tests/SaidPartTests` checks a sentence saying parts within it:
  - it is its own words around them, in the language words said now are in, and the parts keep their languages;
  - it leaves no empty part, its own or one within;
  - one that drops the parts' place, or says it twice, is one part of no language.
- `Domain.Tests/SaidLinesTests` checks an answer's lines:
  - lines said whole and in parts are kept in order, each line its parts joined;
  - a line said whole is in the language it was said in, not the one it is read in;
  - nothing said is no line and no part.
- `Hosts.Tests/LedgerQuotesLanguageTests` checks the agent's lines and the service's answers:
  - a sync's line for a pair unavailable, failing or not served quotes the ledger's words in the language it kept them in, and one quoting nothing is one part;
  - a granted run's line for a local destination or a peer not converged quotes them the same way;
  - a state with no words is quoted by its name, of no language, and a missing row or a convergence is said whole;
  - a real service's answer to a sync, and its report of a deletion, say the ledger's words apart from their own, the other lines whole;
  - a retention pass's report is said in parts, each line whole in the language it is read in.
- `Retention.Tests/PeerRetentionTests`: a granted pass's line of a peer it converged names the set as a part of its own.
- `Hosts.Tests/NoticeWordsTests`: a granted run's line, its parts joined, is the line it was.
- `Api.Tests/ContractAdditiveFieldsTests`: the three fields' wire names, with none read from a pre-1.125 frame.
- `Web.Tests/RetentionApplyCeremonyTests` and `Web.Tests/SnapshotDeletionCeremonyTests`: the console's host relays the parts.
- `Web.DomTests/MaintenanceActionsPseudoLocalisedDomTests` checks every report that draws these lines:
  - a line quoting a ledger's words marks the quote with its language, and the line's own words are not marked;
  - a line from a service before 1.125 is marked whole as of a language not known;
  - in a pseudo-localised browser, lines said whole in its language carry no mark.
- **The red** was the build, against a sentence said within another, an answer's lines, and the three results' parts that did not exist.
- 40 mutants each put back a fault, and every one failed a test:
  - the words before or after the parts within saying no language, an empty part within kept, or the parts within taking the sentence's language;
  - a place said twice parted at its first, or a sentence not parted said in the sentence's language;
  - a line said whole saying no language, a line not its parts joined, or lines in parts added whole;
  - a pair unavailable, failing or not served said whole, its ledger's words quoted in the request's language, a pair in sync saying no language, or a pair named without its destination;
  - a sync's or a retention pass's parts not sent, or a granted pass's peer line said whole;
  - a destination not converged said whole or quoted in the request's language, a state's name quoted in it, a missing row or a convergence saying no language, or a peer said as a destination;
  - a deletion's convergence lines said whole, or its parts or its preview's not sent;
  - the contract not bumped, and a retention pass's or a deletion's parts not relayed;
  - a line drawn from no parts or from the first line's, an older service's line taken as the page's words;
  - each report drawn as before: the sync of every pair and of one, the dry run, the apply, the deletion's preview, and the deletion done and pending.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted (partly built) | Decides [ADR-0237](0237-the-consoles-words-reach-the-browser-in-its-language.md) §5. A request frame names its caller's language (contract 1.117). The service answers it in that language where it is one the machine knows or the pseudo-localised culture, and in its own otherwise. The console's host answers a browser in the language its page is given. Built: §1 to §3, held by `Api.Tests/RequestLanguageTests`, `Hosts.Tests/RequestLanguageServiceTests` and `Web.Tests/ConsoleLanguageTests`; 15 of 15 mutants killed. |
| 2026-12 | Accepted (partly built) | [Amendment 1](#amendment-1-2026-12--an-answer-marked-as-the-words-language): §4 built. The page marks a toast wholly made of the service's or the console's host's answer as its words' language, from a service at 1.117; one from an older service marks only its count and its Dismiss. The host's own words take the service's rule. Held by `Web.DomTests/ViewActionsPseudoLocalisedDomTests`, `Web.DomTests/ConnectionPseudoLocalisedDomTests`, `Web.DomTests/GatesPseudoLocalisedDomTests`, `Web.DomTests/CeremoniesPseudoLocalisedDomTests` and `Web.DomTests/RestoreReviewPseudoLocalisedDomTests`; 13 of 13 mutants killed |
| 2026-12 | Accepted (partly built) | [Amendment 2](#amendment-2-2026-12--a-notice-keeps-the-language-it-was-said-in): §5 decided, and built for a notice. Each word the service keeps keeps the language it was said in, and the service names none of its own. A notice keeps the language of its message's words (contract 1.118), and the page marks the message with it, or as of a language not known where it says none. Held by `Domain.Tests/SaidLanguageTests`, `Application.Tests/NoticeStoreTests`, `Hosts.Tests/NoticeCommandTests`, `Api.Tests/ContractAdditiveFieldsTests` and `Web.DomTests/NoticesPseudoLocalisedDomTests`; 16 of 17 mutants killed, the survivor not told apart until a regional translation |
| 2026-12 | Accepted (partly built) | [Amendment 3](#amendment-3-2026-12--a-jobs-detail-keeps-the-language-it-was-said-in): §5 built for a job's detail. A job keeps the language of its detail's words (contract 1.119), a transition that says nothing keeping both, and the page marks the detail in the history, on a paused card and in a run's report, or as of a language not known where it says none. A resumed run's row says so in a word. Held by `Application.Tests/JobDetailLanguageTests`, `Hosts.Tests/JobsVerbServiceTests`, `Hosts.Tests/PreemptionTests`, `Api.Tests/ContractAdditiveFieldsTests`, `Web.DomTests/JobsPseudoLocalisedDomTests` and `Web.DomTests/JobDialogPseudoLocalisedDomTests`; 16 of 16 mutants killed |
| 2026-12 | Accepted (partly built) | [Amendment 4](#amendment-4-2026-12--a-kept-restore-receipt-keeps-the-language-its-run-said-its-items-in): §5 built for a kept restore receipt. A receipt names the language its run said its items in (receipt schema 14, contract 1.120), and the page marks why each file was not restored with it, or as of a language not known where it names none. An answer the service works out on a lane is said in its caller's language. Held by `Repository.Tests/EndToEnd/RestoreReceiptLanguageTests`, `Repository.Tests/EndToEnd/RestoreOriginalLocationTests`, `Hosts.Tests/RestoreReceiptFilesServiceTests`, `Hosts.Tests/RestoreReceiptsServiceTests`, `Hosts.Tests/RequestLanguageServiceTests`, `Api.Tests/ContractAdditiveFieldsTests` and `Web.DomTests/LettingGoPseudoLocalisedDomTests`; 16 of 16 mutants killed |
| 2026-12 | Accepted (partly built) | [Amendment 5](#amendment-5-2026-12--what-a-snapshot-keeps-is-marked-as-of-a-language-not-known): §5 built for what a snapshot keeps. The snapshot names no language for a failure's words, and none is added, so the page marks them as of a language not known, in a job's report of its failures and in a restore's plan and result. An earlier version's description says the backup's words apart from the restore's, with the folder they were said of (contract 1.121), and a run's result lists them so. Held by `Repository.Tests/EndToEnd/OnlineOnlyCaptureTests`, `Hosts.Tests/EarlierVersionPlanTests`, `Cli.Tests/RestorePlanCommandTests`, `Api.Tests/ContractAdditiveFieldsTests`, `Web.DomTests/RestoreReviewPseudoLocalisedDomTests` and `Web.DomTests/JobDialogPseudoLocalisedDomTests`; 16 of 16 mutants killed |
| 2026-12 | Accepted (partly built) | [Amendment 6](#amendment-6-2026-12--a-log-records-words-are-marked-as-said-in-english-and-what-fills-them-as-of-a-language-not-known): §5 built for the log. A record's template is the log's own words, in English, and what fills its holes and its exception's message name no language. A record says its template's words apart from what fills them (contract 1.122), and the page marks the words as said in English and the rest as of a language not known; a record from an older service is marked whole. Held by `Diagnostics.Tests/LogRecordPartsTests`, `Hosts.Tests/DiagnosticsCommandTests`, `Api.Tests/ContractAdditiveFieldsTests`, `Web.Tests/DiagnosticsRelayTests` and `Web.DomTests/DiagnosticsPseudoLocalisedDomTests`; 19 of 19 mutants killed |
| 2026-12 | Accepted (partly built) | [Amendment 7](#amendment-7-2026-12--a-destinations-ledger-keeps-the-language-its-words-were-said-in): §5 built for what a destination's ledger keeps. The ledger keeps the language why a pair's last sync did not succeed and what its last drill could not do were said in (ledger schema 18), and a row names the language of its detail, the ledger's or the reader's, and of its drill's words (contract 1.123). The page marks each with it, or as of a language not known where it names none. Held by `Application.Tests/DestinationWordsLanguageTests`, `Hosts.Tests/RecoveryDrillTests`, `Api.Tests/ContractAdditiveFieldsTests` and `Web.DomTests/DestinationRowPseudoLocalisedDomTests`; 29 of 29 mutants killed |
| 2026-12 | Accepted (partly built) | [Amendment 8](#amendment-8-2026-12--a-sets-warnings-say-the-words-they-quote-apart-from-their-own): §5 built for a set's warnings. A warning is said in its parts (contract 1.124): the service's words in the request's language, and a destination's detail it quotes in the language the detail was kept with. A sentence that cannot be parted from its quote is one part of no language. The page marks each part, or a warning from an older service whole as of a language not known. Held by `Domain.Tests/SaidPartTests`, `Application.Tests/SetWarningsLanguageTests`, `Hosts.Tests/RecoveryDrillTests`, `Api.Tests/ContractAdditiveFieldsTests` and `Web.DomTests/DestinationRowPseudoLocalisedDomTests`; 28 of 28 mutants killed |
| 2026-12 | Accepted (built) | [Amendment 9](#amendment-9-2026-12--a-syncs-answer-and-a-reports-lines-say-the-ledgers-words-apart-from-their-own): §5 built for an answer's lines, and with it the whole record. A sync's, a retention pass's and a deletion's answer say each line in its parts (contract 1.125): the service's words in the request's language, and why a pair did not sync or converge in the language its ledger kept it with; a state with no words is quoted by its name, of no language. The page marks each part, or a line from an older service whole as of a language not known. Held by `Domain.Tests/SaidPartTests`, `Domain.Tests/SaidLinesTests`, `Hosts.Tests/LedgerQuotesLanguageTests`, `Retention.Tests/PeerRetentionTests`, `Api.Tests/ContractAdditiveFieldsTests`, `Web.Tests/RetentionApplyCeremonyTests`, `Web.Tests/SnapshotDeletionCeremonyTests` and `Web.DomTests/MaintenanceActionsPseudoLocalisedDomTests`; 40 of 40 mutants killed |
| 2026-12 | Accepted (built) | [ADR-0237 Amendment 26](0237-the-consoles-words-reach-the-browser-in-its-language.md#amendment-26-2026-12--the-page-is-declared-in-its-words-language) takes ADR-0237 §4's last step, which this record waited on: the page is declared in its words' language, and a toast wholly an older service's answer, or the host's beside one, is marked as of a language not known, its count with the words' language |
