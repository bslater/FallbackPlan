// FallbackPlan web console (ADR-0036).
//
// The page is a relay's client: every panel renders what the service answered,
// never a state derived here (ADR-0028 §8). The one thing the page adds is
// honesty about its own connection — when the service stops answering, panels
// are marked stale with the age of last contact, never left green and never
// painted failed (NFR-OPS-006).
//
// No framework, no build step, no inline script (the CSP forbids it): plain
// DOM, template strings escaped at every interpolation, and one delegated
// click handler.

// The page's words, in the language the browser asked for (ADR-0237). The
// host writes the module from Page.resx at each request, and an import is
// resolved before a line here runs, so nothing is drawn without its words.
import { lang as WORDS_LANG, words as WORDS } from "/words.js";

/* ---------------------------------------------------------------- token */

const params = new URLSearchParams(location.search);
if (params.get("token")) {
  sessionStorage.setItem("fbp-token", params.get("token"));
  params.delete("token");
  const rest = params.toString();
  history.replaceState(null, "", location.pathname + (rest ? "?" + rest : "") + location.hash);
}
const token = sessionStorage.getItem("fbp-token");

/* ---------------------------------------------------------------- words */

// Every word the page says is named by its key in Page.resx. A key the words
// lack is said as itself, which ConsolePageWordsTests holds never happens; it
// finds a key only where it is written as one, so each is. A word's holes are {0}, {1}, filled by position, so a translation may put them
// in another order. What it says is text: a template escapes it as it escapes
// anything else it interpolates.
function word(key, ...holes) {
  return fillHoles(Object.hasOwn(WORDS, key) ? WORDS[key] : key, holes);
}

// A word said inside markup whose holes hold markup of their own, such as a
// count in bold: the word's text is escaped, and each hole takes what it is
// given as markup, which the caller has escaped.
function wordHtml(key, ...holes) {
  return fillHoles(esc(Object.hasOwn(WORDS, key) ? WORDS[key] : key), holes);
}

function fillHoles(said, holes) {
  return holes.length === 0 ? said
    : said.replace(/\{(\d+)\}/g, (hole, at) => (Number(at) < holes.length ? String(holes[Number(at)]) : hole));
}

// A word that says a count has a form for each plural category its language
// has, as Unicode's plural rules name them (zero, one, two, few, many,
// other), keyed <key>_<category>; English has one and other. The category is
// the words' language's, and a form the words lack is said as other. A count
// beside a unit's abbreviation (min, h, s, MiB) is said by a word of its own.
const PLURAL = new Intl.PluralRules(WORDS_LANG);

function pluralKey(n, key) {
  const form = `${key}_${PLURAL.select(Number(n))}`;
  return Object.hasOwn(WORDS, form) ? form : `${key}_other`;
}

function counted(n, key, ...holes) { return word(pluralKey(n, key), ...holes); }

function countedHtml(n, key, ...holes) { return wordHtml(pluralKey(n, key), ...holes); }

// Items said one after another as the words' language parts them ("a, b, c"
// in English), with no "and": each is a name or a clause of its own. The
// items may be markup; the language's punctuation is not.
const LIST = new Intl.ListFormat(WORDS_LANG, { style: "short", type: "unit" });

function fmtList(items) { return LIST.format(items); }

// A part said from the words, drawn inside one that is not, says its language
// itself while the page is declared English (Amendment 6 of ADR-0237).
function inWords() {
  return WORDS_LANG === document.documentElement.lang ? "" : ` lang="${esc(WORDS_LANG)}"`;
}

// What the service kept to be read later, drawn inside a part said from the
// words, says the language it was said in where that is another; one kept
// before the service said a language is marked as of a language not known
// (ADR-0238 Amendment 2). Language tags are alike whatever their case.
function saidIn(language) {
  return language?.toLowerCase() === WORDS_LANG.toLowerCase() ? "" : ` lang="${esc(language ?? "")}"`;
}

// The same mark, put on an element already made.
function markInWords(el) {
  if (WORDS_LANG !== document.documentElement.lang) el.lang = WORDS_LANG;
}

// The markup names its words rather than writing them: a word on show, one
// holding what the command line spells, set apart as code, a control's name
// (its title and accessible name alike), or a region's accessible name. While the page is declared English, each part said from
// words in another language says so itself (WCAG 3.1.2, ADR-0036
// Amendment 57).
function fillWords() {
  for (const el of document.querySelectorAll("[data-say]")) el.textContent = word(el.dataset.say);
  for (const el of document.querySelectorAll("[data-say-label]")) {
    const label = word(el.dataset.sayLabel);
    el.title = label;
    el.setAttribute("aria-label", label);
  }
  for (const el of document.querySelectorAll("[data-say-aria]")) el.setAttribute("aria-label", word(el.dataset.sayAria));
  for (const el of document.querySelectorAll("[data-say-html]")) {
    el.innerHTML = wordHtml(el.dataset.sayHtml, `<code>${esc(el.dataset.sayCode)}</code>`);
  }
  if (WORDS_LANG !== document.documentElement.lang) {
    for (const el of document.querySelectorAll("[data-words]")) el.lang = WORDS_LANG;
  }
}

/* ---------------------------------------------------------------- trace */

// Which build of this page is running. app.js is embedded in the console
// binary and served with no version marker, so a misbehaving page used to
// be unable to say where it came from — and a stale binary serving an old
// page is exactly the failure this line exists to catch. Bump it when a
// diagnosis needs to tell two builds apart.
const CONSOLE_ASSET_VERSION = "2026-08-24.1";

// Browser-local tracing. Lines go to console.debug — visible once devtools
// shows Verbose — and to a bounded ring that fbpTraceDump() renders for a
// bug report. Nothing is relayed anywhere: the console's relay surface is
// deliberately narrow, and a trace that left the browser would be a log
// channel this product does not have. Call sites must never pass secrets:
// state objects go through a redacting projector (setupView), never raw.
const TRACE_RING = [];
function trace(where, detail) {
  const line = `${new Date().toISOString()} ${where} ${typeof detail === "string" ? detail : JSON.stringify(detail)}`;
  TRACE_RING.push(line);
  if (TRACE_RING.length > 200) TRACE_RING.shift();
  console.debug("[fbp]", line);
}
globalThis.fbpTraceDump = () => TRACE_RING.join("\n");

// The SERVICE session, which is a different thing from the console's bearer
// token above. The bearer token says this browser may talk to this console;
// this says which person is acting on the service behind it. Held per browser
// rather than by the console process, so one console relaying for several
// people does not make every action attributable to whoever signed in first
// (ADR-0045 §5).
let session = sessionStorage.getItem("fbp-session");

// The sign-in screen's own state, kept out of S because it holds a password
// field for as long as somebody is typing in it and nothing else should be
// able to reach it.
let SI = null;

function rememberSession(value) {
  session = value;
  if (value) sessionStorage.setItem("fbp-session", value);
  else sessionStorage.removeItem("fbp-session");
}

const appEl = document.getElementById("app");
const gateEl = document.getElementById("gate");

/* ---------------------------------------------------------------- state */

const S = {
  connected: null,          // null until first answer; then true/false
  signedInUser: null,       // whose session this browser is presenting, per describe_service
  signedInRole: null,       // Owner | Operator, per describe_service — gates the admin controls
  signInRequired: false,    // whether the sign-in screen stands in place of the views
  everRefused: false,       // whether a command has been refused for want of a session
  diagnostics: null,        // DiagnosticsResult, or null before the first read
  logRecords: [],           // LogRecordDescriptor[] newest last, capped for the DOM's sake
  logCursor: 0,             // the sequence to ask from next
  logDropped: false,        // whether this reader has fallen behind the ring
  logLevelFilter: "",       // the minimum level asked for, "" for everything
  bundlePaths: false,       // whether the next diagnostic bundle asks for paths — off until ticked, every time the page loads
  lastContact: null,        // ms epoch of last successful exchange
  desc: null,               // ServiceDescriptionResult
  status: null,             // StatusResult
  sets: [],                 // BackupSetDescriptor[]
  snapshots: [],            // SnapshotDescriptor[]
  restoreRuns: [],          // RestoreRunDescriptor[]: restores the service began and has not seen finish
  jobs: [],                 // JobDescriptor[]
  progress: new Map(),      // jobId -> JobProgress (live, via SSE)
  eta: new Map(),           // jobId -> smoothed completion-rate tracking (trackEta)
  openDests: new Set(),     // "set|destination" boxes the person expanded on the overview
  openSets: new Set(),      // set rows the person expanded on the overview
  setsSeeded: false,        // whether the one-set default-open has been applied once
  updatesHeld: false,       // whether a person holds the figures still: nothing fetched or sent of itself redraws the page
  view: "overview",
  snapshotFilter: "",
  destinations: [],         // DestinationDescriptor[]
  pairings: [],             // PairingDescriptor[]
  attributions: [],         // ReplicaAttributionDescriptor[] — replicas stored here (contract 1.31); [] where the service predates it
  receipts: null,           // ReceiptDescriptor[] newest first (contract 1.33); null until first list_receipts, [] where the service predates it
  receiptsTotal: 0,         // how many are on file for the whole pile (contract 1.35); 0 where the service predates it
  restoreReceipts: null,    // RestoreReceiptDescriptor[] newest first (contract 1.73); null until first list_restore_receipts, [] where the service predates it
  restoreReceiptsTotal: 0,  // how many restore receipts the service keeps (contract 1.73)
  invites: [],              // PairingInviteDescriptor[]
  notices: null,            // NoticeDescriptor[]; null until first list_notices
  noticesHistory: false,    // whether the view includes acknowledged history
  setupRequired: false,     // describe_service said the ceremony is unfinished (ADR-0044)
  setupState: null,         // setup_required | ready (| users_required, from the auth layer)
};

// Paused is deliberately live, not settled (ADR-0047): a suspended run holds
// its place and resumes unattended when a pool slot frees.
const SETTLED = new Set([
  "Complete", "CompletedWithFailures", "Cancelled", "FailedRecoverable", "FailedPermanent", "Skipped",
]);

const PROTECTION = {
  NeverBackedUp: { cls: "", icon: "○", label: word("Protection_NeverBackedUp"), blurb: word("Protection_NeverBackedUpMeans") },
  Captured: { cls: "warn", icon: "◐", label: word("Protection_Captured"), blurb: word("Protection_CapturedMeans") },
  Protected: { cls: "ok", icon: "●", label: word("Protection_Protected"), blurb: word("Protection_ProtectedMeans") },
  Verified: { cls: "ok", icon: "✔", label: word("Protection_Verified"), blurb: word("Protection_VerifiedMeans") },
  Degraded: { cls: "serious", icon: "▲", label: word("Protection_Degraded"), blurb: word("Protection_DegradedMeans") },
  Unrecoverable: { cls: "bad", icon: "✖", label: word("Protection_Unrecoverable"), blurb: word("Protection_UnrecoverableMeans") },
};

// The glance vocabulary (10 §1.1's presentation layer): five words for the
// collapsed row, grouped from the derived state without crossing a
// never-merge rule (NFR-OPS-002) — captured never reads like protected
// (a copy that dies with the machine is not "Healthy"), and degraded never
// reads like unrecoverable. The precise state and its reasons sit one
// expand away; every other surface keeps the full vocabulary.
const GLANCE = {
  NeverBackedUp: { cls: "", icon: "○", label: word("Glance_NeverBackedUp") },
  Captured: { cls: "warn", icon: "▲", label: word("Glance_NeedsAttention") },
  Protected: { cls: "ok", icon: "●", label: word("Glance_Healthy") },
  Verified: { cls: "ok", icon: "●", label: word("Glance_Healthy") },
  Degraded: { cls: "serious", icon: "▲", label: word("Glance_NeedsAttention") },
  Unrecoverable: { cls: "bad", icon: "✖", label: word("Glance_Unrecoverable") },
};

const JOBSTATE = {
  Pending: { cls: "", label: word("JobState_Pending") },
  Scanning: { cls: "accent", label: word("JobState_Scanning") },
  Reading: { cls: "accent", label: word("JobState_Reading") },
  Segmenting: { cls: "accent", label: word("JobState_Segmenting") },
  Packing: { cls: "accent", label: word("JobState_Packing") },
  Uploading: { cls: "accent", label: word("JobState_Uploading") },
  Publishing: { cls: "accent", label: word("JobState_Publishing") },
  Verifying: { cls: "accent", label: word("JobState_Verifying") },
  Complete: { cls: "ok", label: word("JobState_Complete") },
  Paused: { cls: "warn", label: word("JobState_Paused") },
  Retrying: { cls: "warn", label: word("JobState_Retrying") },
  Cancelled: { cls: "", label: word("JobState_Cancelled") },
  FailedRecoverable: { cls: "serious", label: word("JobState_FailedRecoverable") },
  FailedPermanent: { cls: "bad", label: word("JobState_FailedPermanent") },
  CompletedWithFailures: { cls: "warn", label: word("JobState_CompletedWithFailures") },
  Skipped: { cls: "warn", label: word("JobState_Skipped") },
};

const DEST_STATE = {
  "in-sync": { cls: "ok", icon: "●", label: word("DestState_InSync") },
  "behind": { cls: "warn", icon: "◐", label: word("DestState_Behind") },
  "unavailable": { cls: "serious", icon: "◌", label: word("DestState_Unavailable") },
  "failed": { cls: "bad", icon: "✖", label: word("DestState_Failed") },
  "not-supported": { cls: "", icon: "–", label: word("DestState_NotSupported") },
};

// Where a destination sits relative to the source (FR-SNP-007) and where it
// stands on proving possession (FR-VER-006), each a token of the service's
// said in the words; one the page does not know is shown as it came.
const FAILURE_DOMAIN = {
  "same-volume": word("Domain_SameVolume"),
  "same-machine": word("Domain_SameMachine"),
  "same-site": word("Domain_SameSite"),
  "independent": word("Domain_Independent"),
};

const POSSESSION = {
  "proven": word("Possession_Proven"),
  "stale": word("Possession_Stale"),
  "unproven": word("Possession_Unproven"),
  "unprovable (accepted)": word("Possession_UnprovableAccepted"),
};

/* ---------------------------------------------------------------- utils */

function esc(value) {
  return String(value ?? "")
    .replaceAll("&", "&amp;").replaceAll("<", "&lt;").replaceAll(">", "&gt;")
    .replaceAll('"', "&quot;").replaceAll("'", "&#39;");
}

// What a status region says as a person types or ticks, written only when it
// changes. A screen reader announces each change inside a live region, so a
// region written again with the words it already holds says them again, at
// every answer to every keystroke (WCAG 4.1.3, ADR-0036 Amendment 17). A
// refusal in answer to an action is written afresh each time instead, since
// the same refusal twice is two answers.
const saying = new WeakMap();
function say(region, html) {
  if (saying.get(region) === html) return;
  saying.set(region, html);
  region.innerHTML = html;
}

// A field the console refuses is marked so while the refusal stands; what it
// says of the field is the field's description, written beside it, so a
// screen reader landing on the field hears both that it was refused and why
// (WCAG 3.3.1, 4.1.2, ADR-0036 Amendment 21). Words that only guide, such as
// a checklist as a person types, describe a field without marking it.
function markRefused(field, refused) {
  if (!field) return;
  if (refused) field.setAttribute("aria-invalid", "true");
  else field.removeAttribute("aria-invalid");
}

// A size's number is the browser's to format; its unit is a word, since a
// language may abbreviate it in its own way.
const SIZE_UNITS = [
  v => word("Size_B", v), v => word("Size_KiB", v), v => word("Size_MiB", v),
  v => word("Size_GiB", v), v => word("Size_TiB", v), v => word("Size_PiB", v),
];

function fmtBytes(n) {
  if (n == null) return "—";
  let v = Number(n), u = 0;
  while (v >= 1024 && u < SIZE_UNITS.length - 1) { v /= 1024; u++; }
  return SIZE_UNITS[u](fmtDecimals(v, v >= 100 || u === 0 ? 0 : 1));
}

function fmtDecimals(v, digits) {
  return new Intl.NumberFormat(undefined, { useGrouping: false, minimumFractionDigits: digits, maximumFractionDigits: digits }).format(v);
}

function fmtCount(n) { return Number(n ?? 0).toLocaleString(); }

function fmtWhen(ms) {
  if (!ms) return "—";
  const d = new Date(Number(ms));
  return d.toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" });
}

// How long ago, in the words (ADR-0237 Amendment 2): a helper is said in the
// words where it stands, its English unchanged, for every part that calls it.
function rel(ms) {
  if (!ms) return word("Time_Never");
  const s = Math.max(0, (Date.now() - Number(ms)) / 1000);
  if (s < 50) return word("Time_JustNow");
  if (s < 3600) return word("Time_MinutesAgo", Math.round(s / 60));
  if (s < 172800) return word("Time_HoursAgo", Math.round(s / 3600));
  return word("Time_DaysAgo", Math.round(s / 86400));
}

// rel()'s forward twin. A window's next change is ahead of now, and "in 4
// hours" is the shape a person reads it in; rel() would say "-4 h ago".
function until(ms) {
  if (!ms) return "";
  const s = Math.max(0, (Number(ms) - Date.now()) / 1000);
  if (s < 60) return word("Time_InUnderAMinute");
  if (s < 3600) return word("Time_InMinutes", Math.round(s / 60));
  if (s < 172800) return word("Time_InHours", Math.round(s / 3600));
  return word("Time_InDays", Math.round(s / 86400));
}

// The background window governs every set below it, so it belongs on the
// overview's one-line summary rather than in a card of its own (ADR-0069).
// Absent means no window — from a service that has none configured and from
// one older than contract 1.39 alike, which is the same instruction either
// way: draw no line.
function windowNote() {
  const w = S.status?.backgroundWindow;
  if (!w) return "";
  return " " + (w.open
    ? esc(word("Overview_WindowOpen", w.text, until(w.changesAt)))
    : wordHtml("Overview_WindowShut", esc(w.text), `<strong>${esc(word("Overview_Shut"))}</strong>`, esc(until(w.changesAt))));
}

// The limits in force (contract 1.43, ADR-0074; the CPU share since 1.97,
// ADR-0200), beside the window: a paced transfer reads as a slow one, and this
// says why. Nothing at all when nothing is limited, which is also what a
// pre-1.43 service says. The CPU share is of the whole machine, and says so.
function limitsNote() {
  const l = S.status?.backgroundLimits;
  if (!l) return "";
  const parts = [];
  if (l.readLimit) parts.push(word("Overview_LimitRead", l.readLimit.text));
  for (const t of l.transferLimits ?? []) parts.push(word("Overview_LimitTransfer", t.destinationName, t.text));
  if (l.cpuLimit) parts.push(word("Overview_LimitCpu", l.cpuLimit.text));
  return parts.length ? " " + esc(word("Overview_Limited", fmtList(parts))) : "";
}

function setName(backupSetId) {
  const set = S.sets.find(s => s.id === backupSetId);
  return set ? set.name : (backupSetId ? backupSetId.slice(0, 12) + "…" : "—");
}

// A descriptor's capture roots: `roots` is the whole truth from a 1.10
// service; `root` is the pre-multi-root single (ADR-0040).
function rootsOf(set) {
  return set.roots?.length ? set.roots.map(root => root.path) : set.root ? [set.root] : [];
}

function rootsSummary(set) {
  const roots = rootsOf(set);
  return roots.length === 1 ? roots[0] : counted(roots.length, "Set_Folders", fmtCount(roots.length));
}

// A screen reader speaks a symbol by its Unicode name, so one drawn beside
// words that already say what it shows is hidden from assistive technology,
// and one that carries meaning of its own is given the words it means
// (WCAG 1.1.1, ADR-0036 Amendment 23).
function ico(symbol) {
  return `<span aria-hidden="true">${symbol}</span>`;
}

function said(symbol, words) {
  return `<span role="img" aria-label="${esc(words)}">${symbol}</span>`;
}

function badge(meta, label) {
  return `<span class="badge ${meta.cls}">${meta.icon ? ico(meta.icon) : ""} ${esc(label)}</span>`;
}

/* ---------------------------------------------------------------- api */

async function api(command, { signal } = {}) {
  let response;
  if (session) sessionPresentedAt = Date.now();
  try {
    response = await fetch("/api/command", {
      method: "POST",
      headers: session
        ? {
            "Content-Type": "application/json",
            "Authorization": "Bearer " + token,
            "X-FallbackPlan-Session": session,
          }
        : { "Content-Type": "application/json", "Authorization": "Bearer " + token },
      body: JSON.stringify(command),
      signal,
    });
  } catch (error) {
    // An abort is this page changing its mind, not the console failing —
    // and it does real work: the console drops its service connection for
    // the aborted request, which the service takes as a hang-up and cancels
    // the command's work.
    if (error.name === "AbortError") throw new ConsoleError("aborted", "This request was superseded.", false);
    setConnected(false);
    throw new ConsoleError("unreachable", word("Api_NotAnswering"), true);
  }

  if (response.status === 401) { trace("api", `${command?.command ?? "?"} — 401, token refused`); gateEl.hidden = false; appEl.hidden = true; throw new ConsoleError("token", word("Api_TokenRefused"), true); }
  if (response.status === 503) {
    trace("api", `${command?.command ?? "?"} — 503, service not listening`);
    setConnected(false);
    const body = await safeJson(response);
    throw body?.message ? new ConsoleError("unreachable", body.message) : new ConsoleError("unreachable", word("Api_NotListening"), true);
  }
  if (!response.ok) {
    trace("api", `${command?.command ?? "?"} — HTTP ${response.status}`);
    const body = await safeJson(response);
    throw body?.message ? new ConsoleError("transport", body.message)
      : new ConsoleError("transport", word("Api_Answered", response.status), true);
  }

  setConnected(true);
  const body = await response.json();

  // A refusal naming the sign-in is what tells this browser it is anonymous.
  // Read from the answer rather than guessed from the command, because the
  // service is the one that decides whether an installation has accounts.
  if (body?.result === "error" && typeof body.message === "string") {
    // A 1.115 service marks a refusal that came for want of a session, and
    // its words may be in any language. An older one says so only in its
    // English words, so they are read where the service is not known to mark.
    const words = !contractAtLeast(S.desc?.contractVersion, 1, 115);
    const lapsed = body.sessionRefusal === "NotCurrent"
      || (words && body.message.includes("not current"));
    const anonymous = body.sessionRefusal === "NotSignedIn"
      || (words && body.message.includes("has not signed in"));

    // The session this browser held has lapsed — it idled out, was revoked,
    // or did not survive a service restart. Forget it: a dead token
    // re-presented on every request is a doomed resume per poll, for ever.
    // (The 2026-08-25 service log: 581 of them in sixteen minutes.)
    if (session && lapsed) {
      sessionExpired();
    } else if (anonymous) {
      S.everRefused = true;
      S.signInRequired = true;
      renderSignIn();
    }
  }

  return body;
}

// The one transition out of "acting as somebody": forget the dead token so
// requests stop presenting it, stop the event stream so it stops redialling
// with it, and stand the sign-in screen up. The pollers check
// S.signInRequired themselves, so this also quiets them until sign-in.
function sessionExpired() {
  rememberSession(null);
  S.signedInUser = null;
  S.signedInRole = null;
  S.everRefused = true;
  S.signInRequired = true;
  disconnectEvents();
  renderSignIn();
}

async function safeJson(response) { try { return await response.json(); } catch { return null; } }

// `words` says a message is in the words' language, for a place that shows it
// alone: the page's own sentence, said from them, or the console process's,
// beside a service that answers in them.
class ConsoleError extends Error {
  constructor(kind, message, words = answersInWords()) { super(message); this.kind = kind; this.words = words; }
}

// A command whose ServiceError should surface as a toast rather than a throw.
// `refused` hears the reason too, for a place that says it where the person
// is: a toast is drawn at the window's foot and read last, so no place can
// point at it (WCAG 1.3.3, ADR-0036 Amendment 50). `okToast` and `errToast`
// are the page's words; the service's reason is a hole in the refusal.
async function run(command, { okToast, errToast, signal, refused } = {}) {
  try {
    const result = await api(command, { signal });
    if (result.result === "error") {
      toast("bad", word("Toast_Refusal", errToast ?? word("Toast_ServiceRefused"), result.message), { words: true });
      refused?.(result.message);
      return null;
    }
    if (okToast) toast("ok", okToast, { words: true });
    return result;
  } catch (error) {
    if (error.kind === "aborted") return null; // superseded on purpose; nothing to tell anyone
    if (error.kind === "unreachable") toast("warn", word("Api_Unreachable", error.message), { words: true });
    else if (error.kind !== "token") toast("bad", error.message, { words: error.words });
    refused?.(error.message);
    return null;
  }
}

/* ---------------------------------------------------------------- connection */

function setConnected(up) {
  const was = S.connected;
  S.connected = up;
  if (up) S.lastContact = Date.now();
  if (was !== up) { renderConn(); if (up && was === false && !S.updatesHeld) refreshAll(); }
}

function renderConn() {
  const conn = document.getElementById("conn");
  const text = document.getElementById("conn-text");
  const banner = document.getElementById("stale-banner");
  // Held, the dot shows no state: what it would show is as of the hold, and
  // the words beside it say only that updates are held.
  conn.classList.toggle("ok", S.connected === true && !S.updatesHeld);
  conn.classList.toggle("bad", S.connected === false && !S.updatesHeld);
  if (S.connected) {
    text.textContent = word("Shell_Reachable");
    banner.hidden = true;
    document.body.classList.remove("stale");
  } else {
    text.textContent = word("Shell_Unreachable");
    banner.hidden = false;
    banner.textContent = S.lastContact
      ? word("Shell_StaleAsOf", rel(S.lastContact))
      : word("Shell_NeverAnswered", "`fallbackplan-agent run`");
    document.body.classList.add("stale");
  }
  if (S.updatesHeld) text.textContent = word("Shell_UpdatesHeld");
}

/* ---------------------------------------------------------------- refresh */

async function refreshStatus() {
  const result = await api({ command: "get_status" }).catch(() => null);
  if (!result || result.result !== "status") return;
  S.status = result;
  document.getElementById("machine-name").textContent = "· " + result.machineName;
  titlePage();
  const count = document.getElementById("notices-count");
  count.hidden = !result.notices?.length;
  count.textContent = result.notices?.length ?? 0;
  if (S.view === "overview") renderOverview();
  if (S.view === "notices") refreshNotices();
}

async function refreshSets() {
  const result = await api({ command: "list_backup_sets" }).catch(() => null);
  if (result?.result === "backup_sets") S.sets = result.sets;
}

async function refreshJobs() {
  // Bounded ask (contract 1.22): the journal grows for the life of the
  // installation, and one frame cannot carry it forever.
  const result = await api({ command: "list_jobs", activeOnly: false, limit: 200 }).catch(() => null);
  if (!result || result.result !== "jobs") return;
  S.jobs = result.jobs;
  const live = S.jobs.filter(j => !SETTLED.has(j.state)).length;
  const count = document.getElementById("jobs-count");
  count.hidden = live === 0;
  count.textContent = live;
  if (S.view === "jobs") renderJobs();
  // The overview's per-set backup buttons follow the live-job set.
  if (S.view === "overview") renderOverview();
}

async function refreshSnapshots() {
  // A service before contract 1.71 names no run, and answers the ask with
  // an error, which leaves the list empty.
  const [result, runs] = await Promise.all([
    api({ command: "list_snapshots" }).catch(() => null),
    api({ command: "list_restore_runs" }).catch(() => null),
  ]);
  S.restoreRuns = runs?.result === "restore_runs" ? runs.runs : [];
  if (result?.result === "snapshots") S.snapshots = result.snapshots;
  if (S.view === "snapshots") renderSnapshots();
}

// Whether a service's contract version, "major.minor", is at least the one
// named. Two numbers, never text: as text "1.100" sorts before "1.16". A
// version that does not read is no version, so it is never at least anything.
function contractAtLeast(version, major, minor) {
  const parts = /^(\d+)\.(\d+)$/.exec(String(version ?? ""));
  if (!parts) return false;
  const [have, haveMinor] = [Number(parts[1]), Number(parts[2])];
  return have > major || (have === major && haveMinor >= minor);
}

// A service at 1.117 answers each request in the language it names, and the
// console process asks it, and answers for itself, in the language the page's
// words are in (ADR-0238). An older service answers in its own culture.
function answersInWords() {
  return contractAtLeast(S.desc?.contractVersion, 1, 117);
}

async function refreshDesc() {
  const result = await api({ command: "describe_service" }).catch(() => null);
  if (result?.result === "service_description") {
    S.desc = result;
    // A service older than contract 1.13 answers null here, which reads as
    // "cannot tell" and so as no reason to interrupt anybody.
    // kit_required is a value contracts 1.14–1.30 reported between the two;
    // a service still saying it has an unfinished ceremony, and is treated so.
    const wants = result.setupState === "setup_required" || result.setupState === "kit_required";
    const changed = wants !== S.setupRequired || result.setupState !== S.setupState;
    if ((result.setupState ?? null) !== S.setupState) {
      trace("refreshDesc", { setupState: result.setupState ?? null, was: S.setupState, rerenderGate: changed });
    }
    S.setupState = result.setupState ?? null;
    S.signedInUser = result.signedInUser ?? null;
    const roleChanged = (result.signedInRole ?? null) !== S.signedInRole;
    S.signedInRole = result.signedInRole ?? null;

    // Signing in is asked for when the installation has accounts and this
    // browser is not acting as one of them. users_required is the other side
    // of the same question — the installation finished setup and nobody has an
    // account yet — and both are answered by the same screen.
    S.signInRequired = !wants
      && (result.setupState === "users_required"
        || (result.signedInUser === null && contractAtLeast(result.contractVersion, 1, 16) && S.everRefused));

    if (changed) { S.setupRequired = wants; renderSetupGate(); }
    renderSignIn();
    if (S.view === "maintenance") renderMaintenance();
    if (S.view === "diagnostics") renderDiagnostics();
    // The role gates controls in the notices and configuration views as
    // well, and either may have rendered before this answer arrived: a
    // console opened straight onto one asks for its data and for this at
    // once, and the Owner's controls must not wait for the next poll.
    if (roleChanged && S.view === "notices" && S.notices) renderNotices();
    if (roleChanged && S.view === "config") renderConfigBody();
  }
}

function refreshAll() {
  refreshDesc();
  refreshSets().then(() => { refreshStatus(); refreshSnapshots(); });
  refreshJobs();
}

/* ---------------------------------------------------------------- SSE */

let eventSource = null;

function connectEvents() {
  disconnectEvents();

  // The session rides the query the same way the console token does, because
  // EventSource cannot set a header. Without it, an installation with
  // accounts answers every watch with an empty stream that ends at once, and
  // EventSource redials every two seconds for ever — progress never arrives.
  let url = "/api/events?token=" + encodeURIComponent(token);
  if (session) url += "&session=" + encodeURIComponent(session);

  eventSource = new EventSource(url);
  eventSource.onmessage = event => {
    const { progress } = JSON.parse(event.data);
    if (!progress) return;
    if (SETTLED.has(progress.state)) S.eta.delete(progress.jobId);
    else trackEta(progress);
    S.progress.set(progress.jobId, progress);
    if (S.updatesHeld) return;
    if (S.view === "jobs") scheduleJobsRender();
    if (S.view === "overview") scheduleOverviewRender();
  };
  // The console's answer when the session it was handed is dead: stop
  // streaming, show sign-in, and do not redial with the same dead token.
  eventSource.addEventListener("session", () => sessionExpired());
  // EventSource redials on its own; nothing to do on error — the poller is
  // what decides reachability, from actual answers.
}

function disconnectEvents() {
  eventSource?.close();
  eventSource = null;
}

// The stream follows the tab (and the pollers, which already pause on
// hidden): a backgrounded console must not hold a service watch — and
// therefore a hub subscription — that nobody is reading.
function applyVisibility() {
  if (document.hidden) {
    disconnectEvents();
    return;
  }
  if (!S.signInRequired && !S.setupRequired) connectEvents();
  if (!S.updatesHeld) refreshAll();
}

// Smoothed rates per job, fed by every progress event. The estimate runs on
// bytes backed up (contract 1.54), which counts an unchanged file the moment
// it is reused, so a mostly-unchanged run's rate says seconds rather than
// hours. A service without that measure gets a files-per-second estimate:
// its only byte count, bytesSeen, counts archived content alone, and against
// the planned bytes it would promise hours for a backup that reuses its way
// to done in seconds.
function trackEta(progress) {
  const now = performance.now();
  const handled = (progress.filesDone ?? 0) + (progress.filesFailed ?? 0);
  const backedUp = progress.bytesBackedUp ?? 0;
  const track = S.eta.get(progress.jobId);
  if (!track) {
    S.eta.set(progress.jobId, {
      t0: now, t: now, handled, rate: 0, bytes: progress.bytesSeen ?? 0, byteRate: 0, backedUp, backedUpRate: 0,
    });
    return;
  }
  const dt = (now - track.t) / 1000;
  if (dt <= 0 || handled < track.handled) return;
  const instant = (handled - track.handled) / dt;
  // Exponential smoothing over a ~30s window, weighted by the gap between
  // events so a burst of reports does not dominate the average.
  const alpha = 1 - Math.exp(-dt / 30);
  track.rate = track.rate === 0 ? instant : track.rate + alpha * (instant - track.rate);
  // The byte throughput, same smoothing: logical bytes read (bytesSeen),
  // because that is what "how fast is it chewing the source" means.
  const bytes = progress.bytesSeen ?? 0;
  const instantBytes = bytes >= (track.bytes ?? 0) ? (bytes - (track.bytes ?? 0)) / dt : 0;
  track.byteRate = (track.byteRate ?? 0) === 0 ? instantBytes : track.byteRate + alpha * (instantBytes - track.byteRate);
  track.bytes = bytes;
  const instantBackedUp = backedUp >= (track.backedUp ?? 0) ? (backedUp - (track.backedUp ?? 0)) / dt : 0;
  track.backedUpRate = (track.backedUpRate ?? 0) === 0
    ? instantBackedUp
    : track.backedUpRate + alpha * (instantBackedUp - track.backedUpRate);
  track.backedUp = backedUp;
  track.t = now;
  track.handled = handled;
}

// A running job's meter (FR-SVC-006, ADR-0088 and its Amendment 1): three
// equal stages over the counted plan's files — scanned, processed, and stored
// at every destination the run writes to. Scanning has no total until it
// ends, so until then there is no percentage. 100% is for a published
// snapshot, which a live job is not: the meter holds at 99 while the run
// finishes, and the words beside it say what it is doing. A 1.54 service
// counts no files stored, and its bytes backed up stand in for them; an older
// one's files processed do.
function liveMeter(progress) {
  const finishing = progress?.state === "Publishing";
  const handled = (progress?.filesDone ?? 0) + (progress?.filesFailed ?? 0);
  const total = progress?.totalFiles;
  if (total == null) return { determinate: false, ratio: 0, handled, finishing };
  const stored = progress?.filesBackedUp
    ?? (progress?.bytesBackedUp != null && progress?.totalBytes > 0
      ? Math.floor(total * Math.min(1, progress.bytesBackedUp / progress.totalBytes))
      : handled);
  const ratio = total > 0 ? Math.min(99, Math.floor((total + handled + stored) / (3 * total) * 100)) : 99;
  return { determinate: true, ratio, total, handled, stored, finishing };
}

// What a finishing run is doing, with the source-identity hints' count once
// it is writing them.
function finishingHtml(progress) {
  return progress?.hintsTotal != null
    ? countedHtml(progress.hintsTotal, "Jobs_FinishingHints",
      `<b>${fmtCount(progress.hintsWritten ?? 0)}</b>`, `<b>${fmtCount(progress.hintsTotal)}</b>`)
    : esc(word("Jobs_Finishing"));
}

// The live throughput for one job's card: bytes/s while content moves,
// files/s when a reuse-heavy run reads next to nothing, "" until the rate
// has settled enough to mean something.
function jobRate(progress) {
  const track = S.eta.get(progress.jobId);
  if (!track || performance.now() - track.t0 < 5000) return "";
  if (track.byteRate > 1024) return word("Rate_PerSecond", fmtBytes(track.byteRate));
  if (track.rate > 0) return word("Rate_FilesPerSecond", fmtCount(Math.round(track.rate)));
  return "";
}

// The remaining-time estimate for one job's progress, or "" when there is no
// plan or the run is finishing (the step and its count say how far through it
// is). It runs on the bytes backed up where the service counts them, since the
// storing stage ends the job and bytes say how long it takes better than files
// of any size do; an older service's estimate runs on files processed. Held
// back until the rate has settled: an estimate from the first two events is a
// random number with a unit.
function jobEta(progress) {
  const meter = liveMeter(progress);
  if (!meter.determinate || meter.finishing) return "";
  const track = S.eta.get(progress.jobId);
  const byBytes = progress.bytesBackedUp != null && progress.totalBytes > 0;
  const rate = byBytes ? track?.backedUpRate : track?.rate;
  if (!track || performance.now() - track.t0 < 5000 || !(rate > 0)) return word("Eta_Estimating");
  const remaining = byBytes ? progress.totalBytes - progress.bytesBackedUp : meter.total - meter.handled;
  const seconds = Math.max(0, remaining) / rate;
  if (seconds < 5) return word("Eta_AlmostDone");
  if (seconds < 90) return word("Eta_Seconds", Math.round(seconds));
  if (seconds < 5400) return word("Eta_Minutes", Math.round(seconds / 60));
  return word("Eta_Hours", fmtDecimals(seconds / 3600, 1));
}

let jobsRenderQueued = false;
function scheduleJobsRender() {
  if (jobsRenderQueued) return;
  jobsRenderQueued = true;
  requestAnimationFrame(() => { jobsRenderQueued = false; renderJobs(); });
}

let overviewRenderQueued = false;
function scheduleOverviewRender() {
  if (overviewRenderQueued) return;
  overviewRenderQueued = true;
  requestAnimationFrame(() => { overviewRenderQueued = false; renderOverview(); });
}

/* ---------------------------------------------------------------- views */

const VIEWS = ["overview", "snapshots", "jobs", "notices", "config", "maintenance", "diagnostics"];

function route() {
  const view = location.hash.replace("#", "") || "overview";
  S.view = VIEWS.includes(view) ? view : "overview";
  for (const name of VIEWS) {
    document.getElementById("view-" + name).hidden = name !== S.view;
  }
  // The section on show is said as well as drawn, so a screen reader hears
  // which one a person is in (WCAG 4.1.2, ADR-0036 Amendment 20).
  for (const link of document.querySelectorAll(".nav a")) {
    const shown = link.dataset.view === S.view;
    link.classList.toggle("active", shown);
    if (shown) link.setAttribute("aria-current", "page");
    else link.removeAttribute("aria-current");
  }
  ({ overview: renderOverview, snapshots: renderSnapshots, jobs: renderJobs,
     notices: renderNotices, config: renderConfig, maintenance: renderMaintenance,
     diagnostics: renderDiagnostics })[S.view]();
  if (S.view === "config") refreshConfigData();
  if (S.view === "notices") refreshNotices();
  if (S.view === "maintenance") refreshReceipts();
  if (S.view === "maintenance") refreshRestoreReceipts();
  if (S.view === "diagnostics") refreshDiagnostics();
  titlePage();
}

/* ----- the page says which screen is on show (WCAG 2.4.2, ADR-0036 Amendment 26) ----- */
//
// A tab, a window list and a screen reader arriving at the page read its
// title, so it names the screen a person is on: a gate by its heading, a
// view by its name with the machine whose service answers, once it has.
// The console is hidden only while a gate stands over it.

function titlePage() {
  const gate = ["gate", "setup", "signin"].map(id => document.getElementById(id)).find(host => host && !host.hidden);
  const place = gate ? gate.querySelector("h1, h2")?.textContent.trim()
    : document.getElementById("view-" + S.view)?.getAttribute("aria-label");
  const machine = !gate ? S.status?.machineName : null;
  document.title = !place ? "FallbackPlan" : machine ? word("Shell_TitleOn", place, machine) : word("Shell_Title", place);
}

/* ----- overview ----- */

/* ----- a keyboard keeps its place (WCAG 2.1.1, ADR-0036 Amendment 4) ----- */
//
// A view draws again whenever an answer or a progress event arrives, every few
// seconds while a backup runs, and drawing replaces the element a keyboard was
// on. What had focus is found again by what it does, its id or else its tag
// and data, at the same position among its likes, and is given focus back.

function keepPlace(viewId, draw) {
  const view = document.getElementById(viewId);
  const focused = view?.contains(document.activeElement) ? document.activeElement : null;
  const place = focused ? placeOf(focused, view) : null;
  draw();
  if (!place || focused.isConnected) return;
  const again = view.querySelectorAll(place.selector)[place.index] ?? view.querySelector(place.selector);
  again?.focus({ preventScroll: true });
}

function placeOf(element, view) {
  const data = [...element.attributes]
    .filter(attribute => attribute.name.startsWith("data-"))
    .map(attribute => `[${attribute.name}="${CSS.escape(attribute.value)}"]`)
    .join("");
  const selector = element.id ? `#${CSS.escape(element.id)}` : element.tagName.toLowerCase() + data;
  return { selector, index: [...view.querySelectorAll(selector)].indexOf(element) };
}

/* ----- focus an action took away is given back (WCAG 2.4.3, ADR-0036 Amendment 8) ----- */
//
// An action can take the control that had focus away from the keyboard: a
// control is disabled while its work runs, a notice acknowledged is gone, and
// a dialog closed after its opener was drawn again has nothing to give focus
// back to. The browser then leaves focus on the page itself, and the next Tab
// starts again from the top. The place focus last had in a view is kept, and
// focus lost that way goes back to it: the same control if it is there,
// otherwise whatever now holds its position in the view's order. A person who
// moves focus off a control themselves, by pressing on what takes no focus, is
// left where they put it.
//
// An open dialog keeps a place of its own, and the view's waits for it to
// close (ADR-0036 Amendment 10). A dialog drawn again, a step or a screen
// replacing the last, gives focus lost to the page back to the same control
// if the new screen has it, and otherwise to the screen's first control, as
// the browser does when a dialog opens. A screen opened over another, a
// set's section or its confirm step, gives focus back to the control that
// opened it when it gives way (ADR-0036 Amendment 12). Focus is never given
// back to a hidden control: the confirm step hides the screen beneath it,
// the control that opened it among them.

let focusPlace = null;
let dialogPlace = null;

function giveWayTo(opener) {
  if (opener) dialogPlace = opener;
}

function rememberFocus(event) {
  if (toastHost.contains(event.target)) return;
  const view = event.target.closest?.(".view");
  if (view) focusPlace = { view: view.id, ...placeOf(event.target, view), order: focusables(view).indexOf(event.target) };
  else if (dialog.contains(event.target)) dialogPlace = placeOf(event.target, dialog);
  else focusPlace = null;
}

function forgetFocus(event) {
  if (dialog.contains(event.target)) return;
  if (!event.target.closest("button, a[href], input, select, textarea, label, [tabindex]")) focusPlace = null;
}

function focusables(view) {
  return [...view.querySelectorAll("button, a[href], input, select, textarea, [tabindex]")]
    .filter(element => !element.disabled && element.tabIndex >= 0 && element.checkVisibility());
}

function regainFocus() {
  const active = document.activeElement;
  if (active && active !== document.body) return;
  if (dialog.open) {
    const same = dialogPlace && dialog.querySelector(dialogPlace.selector);
    (same && !same.disabled && same.checkVisibility() ? same : focusables(dialog)[0])?.focus();
    return;
  }
  if (!focusPlace) return;
  const view = document.getElementById(focusPlace.view);
  if (!view) return;
  const same = view.querySelectorAll(focusPlace.selector)[focusPlace.index] ?? view.querySelector(focusPlace.selector);
  const order = focusables(view);
  const target = same && !same.disabled ? same : order[Math.min(focusPlace.order, order.length - 1)];
  target?.focus();
}

function renderOverview() { keepPlace("view-overview", drawOverview); }
function renderSnapshots() { keepPlace("view-snapshots", drawSnapshots); }
function renderJobs() { keepPlace("view-jobs", drawJobs); }
function renderNotices() { keepPlace("view-notices", drawNotices); }
function renderDiagnostics() { keepPlace("view-diagnostics", drawDiagnostics); }
function renderMaintenance() { keepPlace("view-maintenance", drawMaintenance); }
function renderConfigBody() { keepPlace("view-config", drawConfigBody); }
function renderReceiptsCard() { keepPlace("view-maintenance", drawReceiptsCard); }
function renderRestoreReceiptsCard() { keepPlace("view-maintenance", drawRestoreReceiptsCard); }

function drawOverview() {
  const el = document.getElementById("view-overview");
  const sets = S.status?.sets ?? [];

  if (!S.status) {
    el.innerHTML = `<h2 tabindex="-1">${esc(word("View_Overview"))}</h2><div class="card empty"><span class="big" aria-hidden="true">⏳</span>${esc(word("Overview_Waiting"))}</div>`;
    return;
  }

  if (sets.length === 0) {
    el.innerHTML = `
      <h2 tabindex="-1">${esc(word("View_Overview"))}</h2>
      <p class="view-sub">${esc(word("Overview_ObservedOn", rel(S.status.observedAt), S.status.machineName))}${windowNote()}${limitsNote()}</p>
      <div class="card empty"><span class="big" aria-hidden="true">🗂</span>
        ${esc(word("Overview_NoSets"))}<br>
        ${wordHtml("Overview_CreateOne", `<a href="#config">${esc(word("View_Configuration"))}</a>`)}
      </div>`;
    return;
  }

  // A lone set opens itself once — a fresh page with a single collapsed
  // row reads empty. Only once: a row the person then closes stays closed.
  if (!S.setsSeeded) {
    if (sets.length === 1) S.openSets.add(sets[0].setName);
    S.setsSeeded = true;
  }

  el.innerHTML = `
    <h2 tabindex="-1">${esc(word("View_Overview"))}</h2>
    <p class="view-sub">${esc(word("Overview_Lead", rel(S.status.observedAt)))}${windowNote()}${limitsNote()}</p>
    <div class="set-stack">${sets.map(renderSetCard).join("")}</div>`;

  // The CSP forbids inline style attributes, so mark widths are set from
  // script — same as the jobs view.
  for (const bar of el.querySelectorAll(".meter > i")) {
    bar.style.width = (bar.dataset.w ?? 0) + "%";
  }

  // The rings, for the same reason: no inline style attribute may appear
  // in the markup, so the arc's length is applied here.
  for (const arc of el.querySelectorAll(".ring-fill")) {
    const pct = Math.max(0, Math.min(100, Number(arc.dataset.pct ?? 0)));
    arc.style.strokeDasharray = String(RING_CIRCUMFERENCE);
    arc.style.strokeDashoffset = String(RING_CIRCUMFERENCE * (1 - pct / 100));
  }

  // The overview re-renders on every status poll and progress event; a box
  // the person opened must not snap shut under them — set rows and the
  // destination boxes inside them alike.
  for (const box of el.querySelectorAll("details.dest")) {
    box.addEventListener("toggle", () => {
      if (box.open) S.openDests.add(box.dataset.dest);
      else S.openDests.delete(box.dataset.dest);
    });
  }
  for (const row of el.querySelectorAll("details.set")) {
    row.addEventListener("toggle", () => {
      if (row.open) S.openSets.add(row.dataset.set);
      else S.openSets.delete(row.dataset.set);
    });
  }
}

// How much of what a destination is owed it holds, as a percentage — or
// null when nobody has counted. Null is NOT zero, and the card must not
// draw it as an empty ring: a destination no pass has reached holds an
// unknown amount, and an empty gauge over it would claim otherwise
// (contract 1.24).
function destCompletion(d) {
  if (d.measuredAt == null) return null;
  // Counted, and the set owes it nothing yet — an archive with no content
  // is completely held by anyone who holds none of it.
  if (!(d.owedBytes > 0)) return 100;
  return Math.max(0, Math.min(100, Math.round(d.heldBytes / d.owedBytes * 100)));
}

// What a destination holds of the set's newest backup, as a share of its files
// (contract 1.55, ADR-0088 Amendment 1): its circle. While the set's run is
// live, the newest backup is the one the run is making. Of the files it has
// scanned, a destination holds those the run has stored there, when it writes
// there (d.inRun); those it found unchanged, which the destination already
// held at the share it held the last backup; and, of the files not reached
// yet, that same share. Otherwise it is the service's count, a sync's live one
// included. It reads 100 only when the destination holds the newest published
// backup whole, and never while a run has stored anything new there that is
// not yet published. Null is not counted, which the circle draws as unknown.
function destHolding(d, progress) {
  const total = progress?.totalFiles;
  if (total > 0) {
    const shareBefore = d.filesTotal == null ? 0 : d.filesHeld == null ? null
      : d.filesTotal > 0 ? d.filesHeld / d.filesTotal : 1;
    if (shareBefore == null) return { percent: null };
    const handled = (progress.filesDone ?? 0) + (progress.filesFailed ?? 0);
    const reused = progress.filesReused ?? 0;
    const stored = liveMeter(progress).stored;
    const walked = d.inRun ? stored : reused * shareBefore;
    const held = Math.min(total, Math.floor(walked + Math.max(0, total - handled) * shareBefore));
    const whole = d.holdsNewest && !(d.inRun && stored > reused) && held >= total;
    const percent = Math.floor(held / total * 100);
    return { percent: whole ? percent : Math.min(99, percent), held, total, missing: total - held };
  }
  if (d.filesHeld == null) return { percent: null };
  if (!(d.filesTotal > 0)) return { percent: d.holdsNewest ? 100 : null, held: 0, total: 0, missing: 0 };
  const percent = Math.floor(d.filesHeld / d.filesTotal * 100);
  return {
    percent: d.holdsNewest ? percent : Math.min(99, percent),
    held: d.filesHeld, total: d.filesTotal, missing: d.filesTotal - d.filesHeld,
  };
}

// What the last restore drill found (contract 1.25). Three states, and the
// console must keep all three apart: never drilled, drilled and passed,
// drilled and failed. The first and the third both mean "this has not been
// shown to work"; only the third means something is wrong, and collapsing
// "never" into either of the others is how an unexercised destination comes
// to look reassuring.
// Which proof the last verification rested on (contract 1.32, 1.34): a
// record's AEAD tag opened at the destination, the whole sealed blob hashed
// against the digest the writer signed, or one leaf of the blob's Merkle
// commitment checked against the signed root. Said beside the possession word
// so a write-only set's "proven" is legible — its data plane can never be
// proved by tag. The three are named apart rather than summed because they
// are different strengths: a chunk proof samples the blob where a digest
// proof reads all of it. Nothing when the service counted none (pre-1.32).
function verificationTiers(d) {
  const parts = [];
  if (d.verifiedSealed > 0) parts.push(counted(d.verifiedSealed, "Tier_Tag", fmtCount(d.verifiedSealed)));
  if (d.verifiedDigest > 0) parts.push(counted(d.verifiedDigest, "Tier_Digest", fmtCount(d.verifiedDigest)));
  if (d.verifiedChunk > 0) parts.push(counted(d.verifiedChunk, "Tier_Chunk", fmtCount(d.verifiedChunk)));
  return parts.length ? ` · ${esc(fmtList(parts))}` : "";
}

// What the pair's last drill read from the replica, as its row keeps it
// (contract 1.108, ADR-0054 Amendment 8); a row with none says nothing, which
// is not nothing read.
function drillRead(d, said) {
  return d.drillReadBytes != null ? word("Drill_Read", said, fmtBytes(d.drillReadBytes)) : said;
}

// What the pair's last drill said, marked with the language it was said in
// where that is not the words' (contract 1.123, ADR-0238 Amendment 7); an
// older service's is marked as of a language not known.
function drillSaid(d, said) {
  return wordHtml("Drill_When", esc(rel(d.drilledAt)), `<span${saidIn(d.drillLanguage)}>${esc(said)}</span>`);
}

function drillLabel(d) {
  if (d.drilledAt == null) {
    return `<span class="detail">${esc(word("Drill_Never"))}</span>`;
  }

  if (d.drillFailure) {
    return `<b class="bad">${esc(word("Drill_Failed"))}</b> <span class="detail">${drillSaid(d, d.drillFailure)}</span>`;
  }

  // A pass with a stated limit (contract 1.27): a write-only set's drill
  // proves the road back as far as the sealed content, and says so rather
  // than claiming a restore it did not perform — or a failure it did not
  // find. Any other limit — content archived, a peer's byte cap, a backup
  // not yet proven there (ADR-0199 Amendment 8) — is the drill's own words
  // beside the files it restored, never called sealed content.
  // From contract 1.116 the row says whether the limit is the sealed content,
  // whatever language the limit is in; an older service's opens in English.
  const restored = d.drillFiles > 0 ? counted(d.drillFiles, "Drill_Restored", fmtCount(d.drillFiles)) : word("Drill_RestoredNone");
  if (d.drillLimit) {
    const sealed = d.drillContentSealed ?? d.drillLimit.startsWith("content sealed:");
    const proved = !sealed ? restored
      : d.drillFiles > 0 ? counted(d.drillFiles, "Drill_Sealed", fmtCount(d.drillFiles)) : word("Drill_SealedNone");
    return `${esc(drillRead(d, proved))} <span class="detail">${drillSaid(d, d.drillLimit)}</span>`;
  }

  return `${esc(drillRead(d, restored))} <span class="detail">${esc(rel(d.drilledAt))}</span>`;
}

// The deep sweep (contract 1.46): when every stored object at the
// destination was last read back and matched its seal. Only a closed circuit
// supports that claim; what the circuit under way has read is progress, and
// is said as progress. A stall is said first, whatever closed before it,
// because a circuit stuck at a blob is the part that needs a person. A
// destination only a person's request reads in full is said as such: drawn
// as "never", it would look overdue. No sweep at all — a kind nothing reads
// back, or a service older than 1.46 — draws no line. A circuit closes past
// what the store holds only in an archival tier (contract 1.66), so only one
// that passed over none says every stored object was read back.
function sweepLabel(d) {
  if (d.deepSweep == null) return null;
  const s = d.deepSweep;
  const cadence = s.intervalDays == null
    ? word("Sweep_OnlyWhenAsked", "verify-destination")
    : counted(s.intervalDays, "Sweep_Every", fmtCount(s.intervalDays));
  const every = s.circuitArchived > 0
    ? counted(s.circuitArchived, "Sweep_EveryStoredBut", fmtCount(s.circuitArchived))
    : word("Sweep_EveryStored");

  if (s.stalls > 0) {
    const where = s.stalledOn
      ? counted(s.stalls, "Sweep_StalledAtBlob", fmtCount(s.stalls))
      : counted(s.stalls, "Sweep_StalledNothing", fmtCount(s.stalls));
    const said = s.circuitClosedAt == null ? where : word("Sweep_StalledSince", where, every, rel(s.circuitClosedAt));
    return `<b class="warn">${esc(word("Sweep_Stopped"))}</b> <span class="detail">${esc(said)}</span>`;
  }

  if (s.circuitClosedAt != null) {
    const next = s.readThisCircuit > 0 ? counted(s.readThisCircuit, "Sweep_NextRead", fmtCount(s.readThisCircuit)) : null;
    return `${esc(word("Sweep_ReadBack", every, rel(s.circuitClosedAt)))} <span class="detail">${esc([next, cadence].filter(Boolean).join(" · "))}</span>`;
  }

  if (s.lastReadAt != null) {
    const read = s.readThisCircuit > 0 ? counted(s.readThisCircuit, "Sweep_ReadSoFar", fmtCount(s.readThisCircuit)) : word("Sweep_UnderWay");
    return `${esc(word("Sweep_FirstRead", read))} <span class="detail">${esc(cadence)}</span>`;
  }

  return `<span class="detail">${esc(word("Sweep_NotYet", cadence))}</span>`;
}

// What a cloud destination's store was asked (contract 1.69): the requests
// sent over the window a bill is read in, by operation, and the bytes both
// ways. No row where nothing is counted — a local path, a peer, a service
// older than 1.69 — because zeros there would say the store was asked
// nothing. A count begun inside the window says when, or a week counted
// would read as a month of little asked.
function requestsLabel(d) {
  if (d.requests == null) return null;
  const r = d.requests;
  const asked = [
    counted(r.puts, "Requests_Put", fmtCount(r.puts)), counted(r.gets, "Requests_Get", fmtCount(r.gets)),
    counted(r.heads, "Requests_Head", fmtCount(r.heads)), counted(r.lists, "Requests_List", fmtCount(r.lists)),
    counted(r.deletes, "Requests_Delete", fmtCount(r.deletes)),
  ].join(" · ");
  const window = r.since == null
    ? counted(r.days, "Requests_Window", fmtCount(r.days), fmtBytes(r.bytesSent), fmtBytes(r.bytesReceived))
    : counted(r.days, "Requests_WindowSince", fmtCount(r.days), fmtWhen(r.since), fmtBytes(r.bytesSent), fmtBytes(r.bytesReceived));
  return `${esc(asked)} <span class="detail">${esc(window)}</span>`;
}

// Where a destination's proof of new backups stands (contract 1.91): the
// backup it was last proven through, and a proof under way said as progress
// — how many of the backup's blobs are proven of how many it needs — never
// as the backup proven. A backup is named by when it was taken, or by its
// identity where the service no longer holds it to say when. No row where the
// service reports neither, or is older than 1.91: drawn empty, it would say
// the destination was proven through nothing.
function newBackupProofLabel(d) {
  const p = d.newBackupProof;
  if (p == null) return null;
  const name = (id, at) => at == null ? word("Proof_Backup", id) : word("Proof_BackupOf", fmtWhen(at));
  const through = p.provenSnapshotId == null ? null : name(p.provenSnapshotId, p.provenCapturedAt);
  if (p.provingSnapshotId == null) return esc(through);

  const tally = p.blobsProven == null || p.blobsLeft == null
    ? null
    : counted(p.blobsProven + p.blobsLeft, "Proof_Blobs", fmtCount(p.blobsProven), fmtCount(p.blobsProven + p.blobsLeft));
  const before = through == null ? word("Proof_NoneYet") : word("Proof_Before", through);

  // A failed proof (contract 1.92) is drawn as a failure, never as a check
  // under way: the backup it was proving, the blob that did not prove, and
  // what still stands at the destination.
  if (p.failedBlob != null) {
    const detail = [word("Proof_DidNotProve", p.failedBlob), tally, before].filter(Boolean).join(" · ");
    return `<b class="bad">${esc(word("Proof_Failed", name(p.provingSnapshotId, p.provingCapturedAt)))}</b> <span class="detail">${esc(detail)}</span>`;
  }

  // At least so many more passes at the destination's share (contract 1.95);
  // nothing where none is left to count, or from a service before it.
  const passes = p.passesLeft > 0 ? counted(p.passesLeft, "Proof_Passes", fmtCount(p.passesLeft)) : null;
  const progress = [tally ?? word("Proof_UnderWay"), passes, before].filter(Boolean).join(" · ");
  return `${esc(word("Proof_Checking", name(p.provingSnapshotId, p.provingCapturedAt)))} <span class="detail">${esc(progress)}</span>`;
}

// A store that holds an object of the replica's own only in an archival
// tier (contract 1.70): nothing restores from there until it is rehydrated,
// whatever the row's state says of the copy, so the card's summary carries a
// badge and its body the object and what a lifecycle rule must leave served.
// Nothing where none is named, or from a service older than 1.70.
function archivedMetadataNote(d) {
  if (d.archivedMetadata == null) return null;
  const held = d.archivedMetadataSince == null
    ? word("Archived_Held", d.archivedMetadata, "blobs/data/")
    : word("Archived_HeldSince", d.archivedMetadata, rel(d.archivedMetadataSince), "blobs/data/");
  return `<b class="bad">${esc(word("Archived_Nothing"))}</b> ${esc(held)}`;
}

// When the set was last walked in full, every folder looked at whatever the
// change journal said (contract 1.82), and when the next falls due (contract
// 1.99), or that the next backup walks in full once it has. Nothing for a set
// whose backups ask no journal: each of them walks in full, and nothing is
// owed a line.
function fullWalkClause(set) {
  if (set.lastFullWalkAt == null) return "";
  const last = `<span title="${esc(word("FullWalk_LastTitle", fmtWhen(set.lastFullWalkAt)))}">${esc(word("FullWalk_Last", rel(set.lastFullWalkAt)))}</span>`;
  return ` · ${nextFullWalkClause(set, last)}`;
}

// The set's first backup at or after the next full walk walks in full: for
// a set with a schedule, the one its full walk starts then unless another
// began first (ADR-0189 Amendment 6); for a set backed up by hand, the next
// one asked for. A service older than 1.99 says nothing of it.
function nextFullWalkClause(set, last) {
  if (set.nextFullWalkAt == null) return last;
  if (Number(set.nextFullWalkAt) <= Date.now()) return wordHtml("FullWalk_ThenDue", last);
  const next = `<span title="${esc(word("FullWalk_NextTitle", fmtWhen(set.nextFullWalkAt)))}">${esc(word("FullWalk_Next", until(set.nextFullWalkAt)))}</span>`;
  return wordHtml("FullWalk_ThenNext", last, next);
}

// How many changed files the set's next backup will take, as the service
// last counted them over the folders the change journal named since its last
// backup (contract 1.83): or that it walks in full, and why on hover. Nothing
// for a set whose backups ask no journal, before the first count, or from a
// service older than 1.83 — none of those is "nothing changed".
function pendingClause(set) {
  const p = set.pendingChanges;
  if (p == null) return "";
  if (p.files == null) {
    return ` · <span data-pending title="${esc(word("Pending_WalksInFullBecause", p.walksInFullBecause))}">${esc(word("Pending_WalksInFull"))}</span>`;
  }
  const countedAt = word("Pending_Counted", fmtWhen(p.countedAt));
  if (p.files === 0) return ` · <span data-pending title="${esc(countedAt)}">${esc(word("Pending_Nothing"))}</span>`;
  // Of them, the online-only ones the backup must download from their
  // provider first (contract 1.86): nothing more where none must.
  const files = fmtCount(p.files);
  const said = !(p.filesToFetch > 0)
    ? counted(p.files, "Pending_Files", files)
    : p.filesToFetch === p.files
      ? counted(p.files, "Pending_FetchAll", files, fmtBytes(p.bytesToFetch))
      : counted(p.files, "Pending_FetchSome", files, fmtCount(p.filesToFetch), fmtBytes(p.bytesToFetch));
  return ` · <span data-pending title="${esc(countedAt)}">${esc(said)}</span>`;
}

// The same count at a glance, on the card itself, only where any are waiting.
function pendingChip(set) {
  const p = set.pendingChanges;
  if (p == null || p.files == null || p.files === 0) return "";
  return `<span class="detail" title="${esc(word("Set_ChangedTitle"))}">${esc(counted(p.files, "Set_Changed", fmtCount(p.files)))}</span>`;
}

// The online-only files the set's last backup could not download from their
// provider (contract 1.84): how many keep the version backed up before and how
// many are not in that backup at all — a full backup keeps none, though older
// ones may hold them — since when backups have been missing some, and on
// hover the file whose download failed and the provider's words — after it the
// backup asked for no other. Since 1.90, the folders it could not list as
// well, how many keep what was backed up before and how many are empty in it,
// and on hover the folder whose listing failed where that came first
// (ADR-0193 Amendment 3). Nothing where the last backup missed none, and from
// a service older than 1.84.
function notFetchedLine(set) {
  const m = set.notFetched;
  if (m == null) return "";
  const said = [];
  const files = Number(m.files), kept = Number(m.keptEarlier), lost = files - kept;
  if (files > 0) {
    said.push(kept === files
      ? counted(files, "NotFetched_FilesAllKept", fmtCount(files))
      : kept === 0
        ? counted(files, "NotFetched_FilesNoneKept", fmtCount(files))
        : counted(files, "NotFetched_FilesSomeKept", fmtCount(files),
          counted(kept, "NotFetched_FilesKept", fmtCount(kept)), counted(lost, "NotFetched_FilesLost", fmtCount(lost))));
  }
  const folders = Number(m.folders ?? 0), foldersKept = Number(m.foldersKeptEarlier ?? 0), empty = folders - foldersKept;
  if (folders > 0) {
    said.push(foldersKept === folders
      ? counted(folders, "NotFetched_FoldersAllKept", fmtCount(folders))
      : foldersKept === 0
        ? counted(folders, "NotFetched_FoldersNoneKept", fmtCount(folders))
        : counted(folders, "NotFetched_FoldersSomeKept", fmtCount(folders),
          counted(foldersKept, "NotFetched_FoldersKept", fmtCount(foldersKept)), counted(empty, "NotFetched_FoldersEmpty", fmtCount(empty))));
  }
  const words = /[.!?]$/.test(m.reason) ? m.reason : `${m.reason}.`;
  // What a person may do instead, with its cost (ADR-0193 Amendment 2).
  const instead = word("NotFetched_Instead");
  // The first failure of either kind stops the backup asking for any other
  // online-only file or folder (ADR-0185 Amendment 7). Only a service that
  // stops so names a folder's listing; one before it went on listing folders
  // after a file's download failed, so that keeps its words.
  const why = m.listing === true
    ? word("NotFetched_ListingWhy", m.path, words, instead)
    : word("NotFetched_DownloadWhy", m.path, words, instead);
  const missed = said.length === 2 ? word("NotFetched_Both", said[0], said[1]) : said[0] ?? "";
  return `<p class="sub" data-not-fetched title="${esc(why)}">${esc(word("NotFetched_Line", missed, rel(m.since)))}</p>`;
}

// A set that leaves its online-only files to their cloud provider
// (contract 1.89), said where a person reads what the set backs up: a file
// new or changed there is in no backup. Nothing for a set that fetches them,
// and from a service older than 1.89.
function leavesOnlineOnlyLine(set) {
  if (set.leavesOnlineOnly !== true) return "";
  return `<p class="sub" data-leaves-online-only>${esc(word("Set_LeavesOnlineOnly"))}</p>`;
}

// Why the set's last backup read live rather than through a volume snapshot
// (contract 1.113), each reason on a line of its own in the service's words.
// Nothing where it gave none — every root read through one, or a set that
// does not ask — and from a service older than 1.113.
function readLiveLines(set) {
  return (set.readLiveBecause ?? []).map(reason => {
    const said = /[.!?]$/.test(reason) ? reason : `${reason}.`;
    return `<p class="sub" data-read-live>${esc(word("Set_ReadLive", said))}</p>`;
  }).join("");
}

// The same counts at a glance, on the card itself.
function notFetchedChip(set) {
  const m = set.notFetched;
  if (m == null) return "";
  const said = [];
  if (Number(m.files) > 0) said.push(counted(Number(m.files), "Set_NotDownloaded", fmtCount(m.files)));
  if (Number(m.folders ?? 0) > 0) said.push(counted(Number(m.folders), "Set_NotListed", fmtCount(m.folders)));
  return `<span class="detail" title="${esc(word("Set_NotFetchedTitle"))}">${esc(fmtList(said))}</span>`;
}

// The ring: an SVG arc whose offset is set from script, because the CSP
// forbids inline style attributes — the same reason the meters' widths are.
// The unknown state draws the track alone rather than a zero-length arc, so
// "nobody has counted" never looks like "holds nothing".
const RING_CIRCUMFERENCE = 113.097;

function ring(percent) {
  const known = percent != null;
  return `<span class="ring ${known ? "" : "unknown"}">
    <svg viewBox="0 0 44 44" aria-hidden="true">
      <circle class="ring-track" cx="22" cy="22" r="18"></circle>
      ${known ? `<circle class="ring-fill" cx="22" cy="22" r="18" data-pct="${percent}"></circle>` : ""}
    </svg>
    <span class="ring-label">${known ? `${percent}<i>%</i>` : "—"}</span>
  </span>`;
}

function renderSetCard(set) {
  const meta = PROTECTION[set.status.state] ?? { cls: "", icon: "?", label: set.status.state, blurb: "" };
  const config = S.sets.find(s => s.name === set.setName);
  // The service refuses a second run per set anyway (it answers with the
  // active job); disabling here just says so before the click.
  const liveJob = config ? S.jobs.find(j => j.backupSetId === config.id && !SETTLED.has(j.state)) : null;
  const running = !!liveJob;

  // The live job in detail, right on the overview: its three stages over the
  // counted plan (liveMeter), indeterminate while scanning.
  const lp = liveJob ? S.progress.get(liveJob.id) : null;
  const lm = liveMeter(lp);
  const lpEta = lp ? jobEta(lp) : "";
  const lpTail = lpEta ? " · " + esc(lpEta) : "";
  const liveRow = liveJob ? `
    <div class="set-live">
      <div class="meter ${lm.determinate ? "" : "indeterminate"}"><i data-w="${lm.ratio}"></i></div>
      <span class="detail">${!lp
        ? esc(word("Set_Starting"))
        : !lm.determinate
          ? esc(lp.state === "Scanning" ? counted(lp.filesSeen, "Jobs_ScanningFound", fmtCount(lp.filesSeen)) : word("Set_BackingUpLive"))
          : lm.finishing
            ? `${finishingHtml(lp)} · ${esc(word("Jobs_Percent", lm.ratio))}`
            : `${esc(counted(lm.total, "Set_Stored", fmtCount(lm.handled), fmtCount(lm.stored), fmtCount(lm.total), word("Jobs_Percent", lm.ratio)))}${lpTail}`}</span>
    </div>` : "";
  const verification = set.status.verification
    ? `<span class="chip" title="${esc(word("Set_VerifiedTitle"))}">
         ${esc(word("Set_Verified", Math.round(set.status.verification.coverage * 100), rel(set.status.verification.verifiedAtUnixMilliseconds)))}
       </span>`
    : "";

  // Vertically stacked, collapsible, in the order backups ship (ADR-0047:
  // higher priority first, ties by name) — the vitals live on the summary
  // line, so a collapsed stack still reads at a glance. Open state is
  // remembered across the frequent overview re-renders.
  const destPriority = name => S.destinations.find(dd => dd.name === name)?.priority ?? null;
  const ordered = [...(set.destinations ?? [])].sort((a, b) => {
    const pa = destPriority(a.name) ?? Number.NEGATIVE_INFINITY;
    const pb = destPriority(b.name) ?? Number.NEGATIVE_INFINITY;
    return pb - pa || a.name.localeCompare(b.name);
  });
  const destinations = ordered.length ? `<div class="dest-stack">${ordered.map(d => {
    // The catch-up window is activity, not alarm (ADR-0050 amendment), and
    // a set with no snapshot yet gives the destination nothing to hold, so
    // it waits rather than falls behind (Amendment 2): the chip keys off the
    // wire reason — rendering the service's answer, never re-deriving
    // (ADR-0028 §8). Any other behind keeps the warn chip.
    const ds = d.reason === "catching-up"
      ? { cls: "accent", icon: "↻", label: word("Dest_Syncing") }
      : d.reason === "awaiting-first-backup"
        ? { cls: "", icon: "○", label: word("Dest_AwaitingFirstBackup") }
        : DEST_STATE[d.state] ?? { cls: "", icon: "?" };
    // The ledger's two full-backup facts (contract 1.19): a pair owed
    // its seed says so — "behind" alone under-describes a destination
    // incrementals will skip until its full backup lands.
    const baseline = d.needsFull
      ? badge({ cls: "warn", icon: "◐" }, word("Dest_AwaitingSeed"))
      : d.baselineCompletedAt
        ? `<span class="detail" title="${esc(word("Dest_HeldTitle", fmtWhen(d.baselineCompletedAt)))}">${wordHtml("Dest_HeldSince", said("✓", word("Dest_Held")), esc(rel(d.baselineCompletedAt)))}</span>`
        : `<span class="detail">${esc(word("Dest_NeverHeld"))}</span>`;
    const key = `${set.setName}|${d.name}`;
    const pr = destPriority(d.name);
    const sweep = sweepLabel(d);
    const requests = requestsLabel(d);
    const archivedMetadata = archivedMetadataNote(d);
    const proof = newBackupProofLabel(d);

    // The card's one caption line: the circle in words, then, while
    // something is moving files here, what — never the job's own counts,
    // which the live row below shows in full. Whether the run writes here is
    // the service's answer (in_run): a staging set's run, and a peer or a
    // destination left out of a direct-ship run, gain nothing from it. How far
    // behind the destination is, is the files not backed up there (ADR-0088
    // Amendment 2), said wherever any are; the bytes held stay a detail.
    const holding = destHolding(d, running && lm.determinate ? lp : null);
    const percent = holding.percent;
    const doing = running
      ? (d.inRun ? (lm.finishing ? word("Dest_Finishing") : word("Dest_BackingUp")) : word("Dest_AfterPublish"))
      : d.syncing ? word("Dest_SyncingNow") : null;
    const notBackedUp = holding.missing > 0 ? counted(holding.missing, "Dest_NotBackedUp", fmtCount(holding.missing)) : "";
    const caption = percent == null
      ? (d.filesTotal == null && !running ? word("Dest_NothingYet") : word("Dest_NotCounted"))
      : doing
        ? counted(holding.total, "Dest_Doing", percent, fmtCount(holding.total), notBackedUp, doing)
        : percent === 100
          ? counted(holding.total, "Dest_HoldsAll", fmtCount(holding.total), rel(d.lastSuccessAt))
          : counted(holding.total, "Dest_Holds", fmtCount(holding.held), fmtCount(holding.total), notBackedUp, rel(d.lastSuccessAt));
    const bytesHeld = destCompletion(d);

    return `<details class="dest" data-dest="${esc(key)}" ${S.openDests.has(key) ? "open" : ""}>
      <summary>
        ${ring(percent)}
        <span class="dest-head">
          <span class="dest-title"><b>${esc(d.name)}</b> <span class="detail">${esc(d.kind)}</span>
            ${badge(ds, ds.label ?? d.state)}
            ${d.needsFull ? badge({ cls: "warn", icon: "◐" }, word("Dest_AwaitingSeed")) : ""}
            ${archivedMetadata ? badge({ cls: "bad", icon: "✖" }, word("Dest_RestoresNothing")) : ""}
            ${pr != null ? `<span class="chip" title="${esc(word("Dest_PriorityTitle"))}">${esc(word("Dest_Priority", pr))}</span>` : ""}</span>
          <span class="detail dest-caption">${esc(caption)}</span>
        </span>
      </summary>
      <div class="dest-body">
        <div><span class="detail">${esc(word("Dest_FullBackup"))}</span><span>${baseline}</span></div>
        ${bytesHeld == null ? "" : `<div><span class="detail">${esc(word("Dest_BytesHeldLabel"))}</span><span>${esc(word("Dest_BytesHeld", fmtBytes(d.heldBytes), fmtBytes(d.owedBytes), bytesHeld))}</span></div>`}
        <div><span class="detail">${esc(word("Dest_FailureDomain"))}</span><span>${esc(FAILURE_DOMAIN[d.failureDomain] ?? d.failureDomain)}</span></div>
        <div><span class="detail">${esc(word("Dest_Possession"))}</span><span>${esc(POSSESSION[d.verification] ?? d.verification)}${verificationTiers(d)}</span></div>
        <div><span class="detail">${esc(word("Dest_RestoreDrill"))}</span><span>${drillLabel(d)}
          <button type="button" class="btn small" data-action="drill" data-set="${esc(set.setName)}" data-destination="${esc(d.name)}"
            title="${esc(word("Dest_RunDrillTitle"))}">${esc(word("Dest_RunDrill"))}</button></span></div>
        ${proof ? `<div><span class="detail">${esc(word("Dest_ProvenBackup"))}</span><span>${proof}</span></div>` : ""}
        ${sweep ? `<div><span class="detail">${esc(word("Dest_DeepVerify"))}</span><span>${sweep}</span></div>` : ""}
        ${requests ? `<div><span class="detail">${esc(word("Dest_Requests"))}</span><span>${requests}</span></div>` : ""}
        <div><span class="detail">${esc(word("Dest_LastSync"))}</span><span>${esc(rel(d.lastSuccessAt))}</span></div>
        ${archivedMetadata ? `<div class="dest-note">${archivedMetadata}</div>` : ""}
        ${d.detail ? `<div class="dest-note detail"${saidIn(d.detailLanguage)}>${esc(d.detail)}</div>` : ""}
        ${d.reason === "catching-up" && set.lastCompletedAt
          ? `<div class="dest-note detail">${esc(word("Dest_CatchingUp", fmtWhen(set.lastCompletedAt), rel(d.lastSuccessAt)))}</div>`
          : ""}
      </div>
    </details>`;
  }).join("")}</div>` : `<p class="sub">${esc(word("Set_NoDestinations"))}</p>`;

  // The destinations' collapse pattern, one level up: the summary line is
  // the glance — name, one of the five glance words, and a slim meter while
  // a run is live ("Backing up" IS the glance then) — and everything else,
  // the precise derived state included, waits behind the expand. Open state
  // is remembered across the frequent overview re-renders.
  const glance = GLANCE[set.status.state] ?? { cls: "", icon: "?", label: set.status.state };

  // The set's own circle: files backed up across all its destinations, the
  // least complete one's figure, and not counted while any one is not.
  const holdings = ordered.map(d => destHolding(d, running && lm.determinate ? lp : null).percent);
  const setPercent = holdings.length && holdings.every(p => p != null) ? Math.min(...holdings) : null;
  return `<details class="set" data-set="${esc(set.setName)}" ${S.openSets.has(set.setName) ? "open" : ""}>
    <summary>
      <b>${esc(set.setName)}</b>
      ${pendingChip(set)}
      ${notFetchedChip(set)}
      ${holdings.length ? `<span class="set-ring" title="${esc(word("Set_FilesAcross"))}">${ring(setPercent)}</span>` : ""}
      ${running
        ? `${badge({ cls: "accent", icon: "◐" }, lm.finishing ? word("Set_Finishing") : word("Set_BackingUp"))}<span class="set-live-mini"><span class="meter ${lm.determinate ? "" : "indeterminate"}"><i data-w="${lm.ratio}"></i></span><span class="detail">${lm.determinate ? esc(word("Jobs_Percent", lm.ratio)) : "…"}</span></span>`
        : badge(glance, glance.label)}
    </summary>
    <div class="set-body">
      <p class="sub">${badge(meta, meta.label)} ${esc(meta.blurb)}</p>
      <p class="sub">${config ? `<span title="${esc(rootsOf(config).join("\n"))}">${esc(rootsSummary(config))}</span> · ` : ""}${esc(set.nextRun ? word("Set_NextRun", fmtWhen(Date.parse(set.nextRun))) : word("Set_ManualOnly"))}${pendingClause(set)}${fullWalkClause(set)}
         ${verification}</p>
      ${notFetchedLine(set)}
      ${leavesOnlineOnlyLine(set)}
      ${readLiveLines(set)}
      ${destinations}
      ${set.status.warnings?.length ? `<ul class="warnings">${set.status.warnings.map((w, i) => `<li>${warningHtml(set.status, w, i)}</li>`).join("")}</ul>` : ""}
      ${liveRow}
      <div class="actions-row">
        <button type="button" class="btn primary small" data-action="backup" data-set="${esc(set.setName)}"
          ${running ? `disabled title="${esc(word("Set_Running"))}"` : ""}>${ico("⛊")} ${esc(word("Set_BackUpNow"))}</button>
        <button type="button" class="btn small" data-action="sync" data-set="${esc(set.setName)}">${ico("⇄")} ${esc(word("Set_Sync"))}</button>
        <button type="button" class="btn small" data-action="what-changed" data-set="${esc(set.setName)}">Δ ${esc(word("Set_WhatChanged"))}</button>
        <button type="button" class="btn small" data-action="backup-walk" data-set="${esc(set.setName)}"
          ${running ? `disabled title="${esc(word("Set_Running"))}"` : `title="${esc(word("Set_WalkTitle"))}"`}>${esc(word("Set_WalkEveryFolder"))}</button>
        <button type="button" class="btn small" data-action="backup-full" data-set="${esc(set.setName)}"
          ${running ? `disabled title="${esc(word("Set_Running"))}"` : ""}>${esc(word("Set_Full"))}</button>
      </div>
    </div>
  </details>`;
}

/* ----- snapshots ----- */

// How the capture was taken (specification 06 §6). The specification's own
// words, not a friendlier paraphrase: "best-effort live capture" and
// "application-consistent" are materially different promises, and a person
// deciding whether to trust a restored database is exactly who this is for.
// A service too old to report it shows nothing rather than claiming "live" on
// its behalf — those are different answers.
function consistencyName(method) {
  switch (method) {
    case 1: return word("Consistency_Live");
    case 2: return word("Consistency_Vss");
    case 3: return word("Consistency_FilesystemSnapshot");
    case 4: return word("Consistency_ApplicationQuiesced");
    default: return word("Consistency_Unknown", method);
  }
}

// How far the capturing machine's clock stood from its peer's (NFR-TIME-002,
// contract 1.47): the peer's clock minus the capturing one's, so positive is
// behind. Relative to the peer, because two clocks disagreeing do not say
// which is wrong. A capture with no reading — and a service older than 1.47 —
// draws nothing, which is not a clock in step. Under two seconds is in step,
// the reading's own uncertainty being half a round trip; from five minutes it
// is a warning, where the machine's stamps stop being fit to compare.
function clockSkew(ms) {
  if (ms == null) return "";
  const magnitude = Math.abs(ms);
  if (magnitude < 2000) return `<div class="detail">${esc(word("Skew_InStep"))}</div>`;

  const seconds = Math.floor(magnitude / 1000);
  const units = [[Math.floor(seconds / 86400), n => word("Span_Days", n)], [Math.floor(seconds / 3600) % 24, n => word("Span_Hours", n)],
    [Math.floor(seconds / 60) % 60, n => word("Span_Minutes", n)], [seconds % 60, n => word("Span_Seconds", n)]];
  const first = units.findIndex(([n]) => n > 0);
  const parts = units.slice(first, first + 2).filter(([n]) => n > 0).map(([n, say]) => say(n));
  const span = parts.length > 1 ? word("Span_Pair", ...parts) : parts[0];
  const text = ms > 0 ? word("Skew_Behind", span) : word("Skew_Ahead", span);
  return magnitude >= 300000
    ? `<div class="detail"><b class="warn">${esc(text)}</b></div>`
    : `<div class="detail">${esc(text)}</div>`;
}

// A capture time that does not fit the order its writer published it in
// (FR-GC-012, contract 1.48). Retention keeps the snapshot on account of it,
// so the row says so as a warning. Nothing is drawn for a capture that fits,
// or from a service older than 1.48.
function implausibleCaptureTime(direction) {
  if (direction == null) return "";
  const text = direction === "behind"
    ? word("Implausible_Behind")
    : direction === "ahead"
      ? word("Implausible_Ahead")
      : word("Implausible_Other", direction);
  return `<div class="detail"><b class="warn">${esc(text)}</b></div>`;
}

// Each deletion dialog's own number, so a dry run that answers late can tell
// whether the dialog it was asked for is still the one showing.
let deletionDialogs = 0;

// A deletion a person asked for that is still waiting on copies (FR-GC-013,
// contract 1.51): the snapshot stays on this machine until every copy has let
// it go, so the row says which it is waiting on. Nothing is drawn for a snapshot
// nobody asked to delete, or from a service older than 1.51.
function deletionPending(awaiting) {
  if (awaiting == null) return "";
  const text = awaiting.length
    ? word("Deletion_WaitingOn", fmtList(awaiting))
    : word("Deletion_LetGo");
  return `<div class="detail"><b class="warn">${esc(text)}</b></div>`;
}

function drawSnapshots() {
  const el = document.getElementById("view-snapshots");
  // One timeline, newest first across every set. list_snapshots gives each
  // set newest first but one set after another, and the browser's
  // older/newer rail reads that order from S.snapshots, so sort a copy.
  const snapshots = [...S.snapshots].sort((a, b) => Number(b.capturedAt) - Number(a.capturedAt))
    .filter(s => !S.snapshotFilter || s.backupSetId === S.snapshotFilter);

  const filter = S.sets.length > 1 ? `
    <label class="field" for="snapshot-filter">${esc(word("Snapshots_FilterSet"))}</label>
    <select id="snapshot-filter" data-action-change="filter-snapshots">
      <option value="">${esc(word("Snapshots_AllSets"))}</option>
      ${S.sets.map(s => `<option value="${esc(s.id)}" ${s.id === S.snapshotFilter ? "selected" : ""}>${esc(s.name)}</option>`).join("")}
    </select>` : "";

  el.innerHTML = `
    <h2 tabindex="-1">${esc(word("View_Snapshots"))}</h2>
    <p class="view-sub">${esc(word("Snapshots_Lead"))}</p>
    ${renderUnfinishedRuns()}
    <div class="actions-row">
      <label class="btn small" for="kept-plan-file">${esc(word("Snapshots_RunKeptPlan"))}</label>
    </div>
    ${filter}
    ${snapshots.length === 0
      ? `<div class="card empty mt"><span class="big" aria-hidden="true">📸</span>${esc(word("Snapshots_None"))}</div>`
      : `<div class="card mt"><div class="table-wrap"><table class="data">
          <thead><tr><th>${esc(word("Snapshots_ColumnCaptured"))}</th><th>${esc(word("Snapshots_ColumnSet"))}</th>
            <th class="num">${esc(word("Snapshots_ColumnFiles"))}</th><th>${esc(word("Snapshots_ColumnCapture"))}</th>
            <th>${esc(word("Snapshots_ColumnDestinations"))}</th><th aria-label="${esc(word("Snapshots_ColumnActions"))}"></th></tr></thead>
          <tbody>${snapshots.map(s => `
            <tr>
              <td><b>${esc(fmtWhen(s.capturedAt))}</b><div class="detail mono">${esc(s.snapshotId.slice(0, 16))}…</div>
                  ${implausibleCaptureTime(s.implausibleCaptureTime)}
                  ${deletionPending(s.deletionPending)}</td>
              <td>${esc(setName(s.backupSetId))}</td>
              <td class="num">${fmtCount(s.files)}</td>
              <td>${s.captureStatus === 1 ? badge({ cls: "ok", icon: "✔" }, word("Snapshots_Complete")) : badge({ cls: "warn", icon: "◐" }, word("Snapshots_Partial"))}
                  ${s.consistencyMethod == null ? "" : `<div class="detail">${esc(consistencyName(s.consistencyMethod))}</div>`}
                  ${clockSkew(s.observedClockSkewMs)}</td>
              <td>${(s.destinations ?? []).map(d => `<span class="chip">${esc(d)}</span>`).join(" ") || "<span class='detail'>—</span>"}</td>
              <td>
                <button type="button" class="btn small" data-action="browse" data-snapshot="${esc(s.snapshotId)}" data-set-id="${esc(s.backupSetId)}">${esc(word("Snapshots_Browse"))}</button>
                <button type="button" class="btn small" data-action="restore" data-snapshot="${esc(s.snapshotId)}" data-path="">${esc(word("Snapshots_Restore"))}</button>
                <button type="button" class="btn small danger" data-action="delete-snapshot" data-snapshot="${esc(s.snapshotId)}" data-set="${esc(s.backupSetId)}">${esc(word("Snapshots_Delete"))}</button>
              </td>
            </tr>`).join("")}</tbody>
        </table></div></div>`}`;
}

// The restores the service began and has not seen finish (ADR-0116): stopped,
// failing files, or cut short with the service or the machine. Named without
// the paths they were asked for, which need the passphrase (ADR-0089).
function renderUnfinishedRuns() {
  if (!S.restoreRuns?.length) return "";
  return `
    <div class="card mt" id="unfinished-runs">
      <h3>${esc(word("Unfinished_Heading"))}</h3>
      <p class="dlg-sub">${esc(word("Unfinished_Lead"))}</p>
      ${S.restoreRuns.map(runDescriptor => `
        <div class="notice">
          <span class="text">${describeRun(runDescriptor)}
            <span class="subtle" title="${esc(fmtWhen(runDescriptor.beganAt))}">${esc(word("Unfinished_Begun", rel(runDescriptor.beganAt)))}</span>${runDescriptor.held
              ? ` <span class="subtle">${esc(word("Unfinished_Holds", fmtBytes(runDescriptor.held)))}</span>` : ""}</span>
          <button type="button" class="btn small" data-action="resume-run" data-run="${esc(runDescriptor.run)}">${esc(word("Unfinished_Resume"))}</button>
          <button type="button" class="btn small" data-action="forget-run" data-run="${esc(runDescriptor.run)}">${esc(word("Unfinished_LetGo"))}</button>
        </div>`).join("")}
      ${S.restoreRuns.length > 1 ? `
      <div class="actions-row">
        <button type="button" class="btn small" data-action="forget-all-runs">${esc(word("Unfinished_LetAllGo"))}</button>
      </div>` : ""}
    </div>`;
}

// Each is let go by its name, as one at a time is (ADR-0163), and one the
// service will not let go is named in its words while every other is still
// asked, so the person learns which before the dialog closes. What a by-age
// let-go leaves is said beside it (ADR-0169): how many are too young, and by
// name any that cannot be judged.
async function letEachGo(names, ask, stays = { note: "", named: [] }) {
  if (!names.length && !stays.note && !stays.named.length) {
    closeDialog();
    toast("warn", word("LetGo_NothingLeft"), { words: true });
    return;
  }
  const refused = [];
  for (const name of names) {
    const answer = await api(ask(name)).catch(error => ({ result: "error", message: error.message }));
    if (answer.result === "error") refused.push({ name, message: answer.message });
  }
  const went = names.length ? counted(names.length, "LetGo_Went", fmtCount(names.length)) : word("LetGo_NoneWent");
  const said = stays.note ? word("LetGo_Join", went, stays.note) : went;
  if (!refused.length && !stays.named.length) {
    closeDialog();
    toast(names.length ? "ok" : "warn", said, { words: true });
    return;
  }
  const some = counted(names.length, "LetGo_SomeWent", fmtCount(names.length - refused.length), fmtCount(names.length));
  const named = list => list.map(({ name, message }) =>
    `<li>${wordHtml("LetGo_Named", `<span class="mono">${esc(name)}</span>`, esc(message))}</li>`).join("");
  openDialog(`
    <div id="letting-go"${inWords()}>
    <h3>${esc(refused.length ? word("LetGo_NotEvery") : word("LetGo_SomeStay"))}</h3>
    ${refused.length ? `
    <p class="dlg-sub">${esc(word("LetGo_Join", stays.note ? word("LetGo_Join", some, stays.note) : some, word("LetGo_WouldNot")))}</p>
    <ul class="warnings">${named(refused)}</ul>` : `
    <p class="dlg-sub">${esc(said)}</p>`}
    ${stays.named.length ? `
    <p class="dlg-sub">${esc(word("LetGo_TheseStay"))}</p>
    <ul class="warnings">${named(stays.named)}</ul>` : ""}
    <div class="dlg-actions">
      <button type="button" class="btn primary" data-action="close-dialog">${esc(word("LetGo_Close"))}</button>
    </div>
    </div>`);
}

// The days a by-age let-go goes by, as the command line's --older-than-days
// takes them (ADR-0164, ADR-0165): empty is every one, and anything but a
// whole number of at least one is refused before anything is asked to go.
// What is older ended, or began, before the cutoff, never before the epoch.
function olderThanDays(id) {
  const raw = (document.getElementById(id)?.value ?? "").trim();
  if (!raw) return { days: null };
  if (!/^[0-9]+$/.test(raw) || Number(raw) < 1) return { refused: true };
  const days = Number(raw);
  return { days, cutoff: Math.max(0, Date.now() - days * 86_400_000), within: counted(days, "LetGo_Days", fmtCount(days)) };
}

// Each the dialog would let go, ticked, so letting every one go is still
// one click; one the person unticks is kept (ADR-0169 Amendment 1).
function pickList(items, note) {
  return `
      <p class="dlg-sub">${esc(note)}</p>
      <div class="picks">${items.map(({ name, label }) => `
        <label class="check-row"><input type="checkbox" data-pick="${esc(name)}" checked>
          <span class="mono">${esc(name)}</span>${label ? ` <span class="subtle">· ${esc(label)}</span>` : ""}</label>`).join("")}
      </div>`;
}

// Read as the person confirms, before the service is asked again, so what
// is kept is what they left unticked, by name.
function untickedPicks() {
  return new Set([...document.querySelectorAll("#dialog input[data-pick]")]
    .filter(box => !box.checked).map(box => box.dataset.pick));
}

// What stays besides what the service would not let go, in one sentence per
// reason, so a by-age let-go and a choice read together. The sentence for
// those too young is the caller's, since a run begins and a receipt's run ends.
function staysNote(younger, unticked) {
  const untickedSaid = unticked ? counted(unticked, "LetGo_Unticked", fmtCount(unticked)) : "";
  return younger && untickedSaid ? word("LetGo_Join", younger, untickedSaid) : younger || untickedSaid;
}

function daysField(id, label) {
  return `
      <label class="field" for="${id}">${esc(label)} <span class="sub">${esc(word("LetGo_DaysOptional"))}</span></label>
      <input id="${id}" type="text" inputmode="numeric" autocomplete="off" placeholder="${esc(word("LetGo_DaysEvery"))}">`;
}

/* ----- a kept plan run as it was approved (ADR-0118) ----- */

// The console process reads the file with the reader the command line uses,
// and holds a plan made now to it with the same comparison, so a file and a
// change read the same from either client.
async function keptPlanPost(endpoint, body, refused) {
  let response;
  try {
    response = await fetch(endpoint, {
      method: "POST",
      headers: session
        ? { "Content-Type": "application/json", "Authorization": "Bearer " + token, "X-FallbackPlan-Session": session }
        : { "Content-Type": "application/json", "Authorization": "Bearer " + token },
      body: JSON.stringify(body),
    });
  } catch {
    toast("warn", word("Rst_ConsoleStopped"), { words: true });
    refused?.(word("Rst_ConsoleStopped"));
    return null;
  }
  const answer = await safeJson(response);
  if (!response.ok || answer?.result === "error") {
    const why = answer?.message || word("Rst_KeptUnread");
    toast("bad", why, { words: !answer?.message || answersInWords() });
    refused?.(why);
    return null;
  }
  return answer;
}

async function keptPlanChosen(input) {
  const file = input.files?.[0];
  // Cleared, so the same file chosen again is read again.
  input.value = "";
  if (!file) return;
  const text = await file.text();
  const read = await keptPlanPost("/api/restore-plan-read", { text });
  if (!read) return;
  // Asked again before a plan is called foreign: the list may not have come
  // yet, or may be older than the backup the plan is of.
  let row = S.snapshots.find(candidate => candidate.snapshotId === read.run.snapshotId);
  if (!row) {
    await refreshSnapshots();
    row = S.snapshots.find(candidate => candidate.snapshotId === read.run.snapshotId);
  }
  if (!row) {
    toast("warn", word("Kept_Foreign", file.name, read.run.snapshotId.slice(0, 16)), { words: true });
    return;
  }
  if (B) { run({ command: "close_restore_source", sourceId: B.source }); B = null; }
  openRestoreWizard({ kept: { ...read, text, name: file.name, setId: row.backupSetId } });
}

/* The kept run, in words: what it restores, where, and how. */
function describeKeptRun(kept) {
  const runShape = kept.run;
  const paths = runShape.paths?.length ? runShape.paths : runShape.path ? [runShape.path] : [];
  const what = paths.length ? fmtList(paths.map(path => `<span class="mono">${esc(path)}</span>`)) : esc(word("Rst_KeptAll"));
  const where = runShape.target === "original"
    ? esc(word("Run_ToOrigin"))
    : wordHtml("Run_ToFolder", `<span class="mono">${esc(runShape.outputDirectory ?? "")}</span>`);
  const backup = `<span class="mono">${esc(runShape.snapshotId.slice(0, 16))}</span>`;
  return fmtList([wordHtml("Rst_KeptRun", what, backup, where), ...runHow(runShape)]);
}

/* A restore run, as a person chooses whether to resume it. */
function describeRun(runDescriptor) {
  const where = runDescriptor.outputDirectory
    ? wordHtml("Run_ToFolder", `<span class="mono">${esc(runDescriptor.outputDirectory)}</span>`)
    : esc(word("Run_ToOrigin"));
  const run = `<span class="mono">${esc(runDescriptor.run)}</span>`;
  const backup = `<span class="mono">${esc(runDescriptor.snapshotId.slice(0, 16))}</span>`;
  const what = runDescriptor.set
    ? wordHtml("Run_OfSet", run, backup, `<b>${esc(runDescriptor.set)}</b>`, where)
    : wordHtml("Run_NoSet", run, backup, where);
  return fmtList([what, ...runHow(runDescriptor)]);
}

// How a run writes, each said whole: in place, and its answer to a file in
// the way, of which the service gives two, and one from a newer service as
// it came.
function runHow(runDescriptor) {
  const how = runDescriptor.inPlace ? [esc(word("Run_InPlace"))] : [];
  if (runDescriptor.existing === "rename") how.push(esc(word("Run_Rename")));
  else if (runDescriptor.existing === "overwrite") how.push(esc(word("Run_Overwrite")));
  else if (runDescriptor.existing) how.push(esc(word("Run_Existing", runDescriptor.existing)));
  return how;
}

/* ----- jobs ----- */

// Jobs the user has commanded away, by id — the card shows "Cancelling…"
// and disarms its button until the journal settles the job. Client-side
// courtesy state only; the journal stays the authority.
const CANCELLING = new Set();

function drawJobs() {
  const el = document.getElementById("view-jobs");
  const live = S.jobs.filter(j => !SETTLED.has(j.state));
  for (const id of CANCELLING) {
    if (!live.some(j => j.id === id)) CANCELLING.delete(id);
  }
  const settled = [...S.jobs.filter(j => SETTLED.has(j.state))].reverse().slice(0, 50);

  el.innerHTML = `
    <h2 tabindex="-1">${esc(word("View_Jobs"))}</h2>
    <p class="view-sub">${esc(word("Jobs_Lead"))}</p>
    ${live.length ? `<div class="grid cols-2">${live.map(renderLiveJob).join("")}</div>` : ""}
    ${settled.length === 0 && live.length === 0
      ? `<div class="card empty"><span class="big" aria-hidden="true">🕘</span>${esc(word("Jobs_None"))}</div>`
      : settled.length ? `<div class="card ${live.length ? "mt" : ""}"><h3>${esc(word("Jobs_History"))}</h3>
        <div class="table-wrap"><table class="data">
          <thead><tr><th>${esc(word("Jobs_ColumnStarted"))}</th><th>${esc(word("Jobs_ColumnSet"))}</th><th>${esc(word("Jobs_ColumnOutcome"))}</th><th>${esc(word("Jobs_ColumnSnapshot"))}</th><th>${esc(word("Jobs_ColumnDetail"))}</th></tr></thead>
          <tbody>${settled.map(j => `
            <tr class="rowlink" data-action-row="job-details" data-job="${esc(j.id)}">
              <td><button type="button" class="link-button" data-action="job-details" data-job="${esc(j.id)}"
                aria-label="${esc(word("Jobs_RunDetails", fmtWhen(j.startedAt)))}">${esc(fmtWhen(j.startedAt))}</button></td>
              <td>${esc(setName(j.backupSetId))}</td>
              <td>${badge(JOBSTATE[j.state] ?? { cls: "", label: j.state }, (JOBSTATE[j.state] ?? { label: j.state }).label)}</td>
              <td class="mono detail">${j.snapshotId ? esc(j.snapshotId.slice(0, 16)) + "…" : "—"}</td>
              <td class="detail job-detail"${j.detail ? saidIn(j.detailLanguage) : ""}>${esc(j.detail ?? "")}</td>
            </tr>`).join("")}</tbody>
        </table></div></div>` : ""}`;

  // The CSP forbids inline style attributes, so mark widths are set from
  // script — the one place a computed style is applied.
  for (const bar of el.querySelectorAll(".meter > i")) {
    bar.style.width = (bar.dataset.w ?? 0) + "%";
  }
}

function truncateMiddle(path, max) {
  // The middle gives way first: the top folder survives at the front, the
  // parent folder and the file name survive at the back — the two things
  // that identify what is being processed. The full path rides the title.
  if (!path || path.length <= max) return path ?? "";
  const sep = path.includes("\\") ? "\\" : "/";
  const parts = path.split(/[\\/]/).filter(Boolean);
  const name = parts[parts.length - 1] ?? path;
  const parent = parts.length > 1 ? parts[parts.length - 2] : "";
  const head = parts.length > 2 ? parts[0] : "";
  const tail = parent && parts.length > 2 ? `${parent}${sep}${name}` : name;
  const framed = head ? `${head}${sep}…${sep}${tail}` : `…${sep}${tail}`;
  if (framed.length <= max) return framed;
  // Even the frame is too long: keep the end of the path, where the name is.
  return "…" + path.slice(-(max - 1));
}

function renderLiveJob(job) {
  const progress = S.progress.get(job.id);
  // The journal outranks the progress stream for Paused (ADR-0047
  // Amendment 1): a suspended run's engine is silent, so the last progress
  // event still says Packing while the truth is "parked for a
  // higher-priority run".
  const paused = job.state === "Paused";
  // A commanded cancel outranks both the journal and the stream: neither has
  // caught up with the operator yet, so the only source that knows the run is
  // stopping is the click that stopped it.
  const cancelling = CANCELLING.has(job.id);
  const meta = cancelling
    ? { cls: "warn", label: word("Jobs_Cancelling") }
    : JOBSTATE[paused ? "Paused" : (progress?.state ?? job.state)] ?? { cls: "accent", label: job.state };
  // The meter is the job's three stages over the counted plan (liveMeter).
  // Reused files are a subset of done, so files handled are done plus
  // failed — never reused added on top.
  const meter = liveMeter(progress);
  const total = progress?.totalFiles;
  const handled = meter.handled;
  const counting = !paused && progress?.state === "Scanning" && total == null;
  const scanning = !paused && (!progress || !meter.determinate);
  const eta = progress ? jobEta(progress) : "";
  const rate = progress ? jobRate(progress) : "";
  const bold = n => `<b>${fmtCount(n)}</b>`;

  // A paused job's detail is the service's, shown as it came (ADR-0237 §5)
  // and marked with the language it was said in (ADR-0238 Amendment 3).
  return `<div class="card job-live">
    <h3>${esc(setName(job.backupSetId))} ${badge(meta, meta.label)}</h3>
    <p class="sub">${wordHtml("Jobs_CardStarted", `<span class="mono">${esc(job.id)}</span>`, esc(rel(job.startedAt)))}</p>
    ${paused ? `<p class="sub job-detail"${job.detail ? saidIn(job.detailLanguage) : ""}>${esc(job.detail || word("Jobs_Suspended"))}</p>` : ""}
    ${!paused && progress?.currentFile
      ? `<p class="sub mono job-file" title="${esc(progress.currentFile)}">${esc(truncateMiddle(progress.currentFile, 72))}</p>`
      : ""}
    <div class="meter ${scanning ? "indeterminate" : ""}"><i data-w="${meter.ratio}"></i></div>
    ${progress ? `<div class="job-stats">
        ${counting
          ? `<span>${countedHtml(progress.filesSeen, "Jobs_ScanningFound", bold(progress.filesSeen))}</span>`
          : meter.determinate && meter.finishing
            ? `<span>${finishingHtml(progress)} · <b>${esc(word("Jobs_Percent", meter.ratio))}</b></span>`
            : meter.determinate
              ? `<span><b>${esc(word("Jobs_Percent", meter.ratio))}</b> · ${countedHtml(total, "Jobs_Scanned", bold(total))} · ${countedHtml(handled, "Jobs_Processed", bold(handled))} · ${countedHtml(total, "Jobs_StoredOf", bold(meter.stored), bold(total))}</span>`
              : `<span>${countedHtml(handled, "Jobs_FilesSoFar", bold(handled))}</span>`}
        ${progress.bytesBackedUp != null && progress.totalBytes > 0 && !meter.finishing
          ? `<span>${wordHtml("Jobs_BytesStored", `<b>${esc(fmtBytes(progress.bytesBackedUp))}</b>`, `<b>${esc(fmtBytes(progress.totalBytes))}</b>`)}</span>`
          : ""}
        ${eta ? `<span>${esc(eta)}</span>` : ""}
        ${rate ? `<span><b>${esc(rate)}</b></span>` : ""}
        <span>${countedHtml(progress.filesReused, "Jobs_Unchanged", bold(progress.filesReused))}</span>
        ${progress.filesFailed ? `<span>${countedHtml(progress.filesFailed, "Jobs_Failed", bold(progress.filesFailed))}</span>` : ""}
        <span>${wordHtml("Jobs_WrittenOfRead", `<b>${esc(fmtBytes(progress.bytesStored))}</b>`, `<b>${esc(fmtBytes(progress.bytesSeen))}</b>`)}</span>
      </div>` : `<div class="job-stats"><span>${esc(word("Jobs_WaitingForProgress"))}</span></div>`}
    <div class="actions-row">
      <button type="button" class="btn small" data-action="cancel-job" data-job="${esc(job.id)}"
        ${cancelling ? "disabled" : ""}>${cancelling ? esc(word("Jobs_Cancelling")) : `${ico("✕")} ${esc(word("Jobs_Cancel"))}`}</button>
    </div>
  </div>`;
}

/* ----- notices ----- */

async function refreshNotices() {
  const result = await api({ command: "list_notices", includeAcknowledged: S.noticesHistory }).catch(() => null);
  if (result?.result === "notices") { S.notices = result.notices; renderNotices(); }
}

function drawNotices() {
  const el = document.getElementById("view-notices");
  const notices = S.notices ?? [];
  const pending = notices.filter(notice => !notice.acknowledgedAt);
  // A notice's message is the service's, shown as it came and marked with the
  // language it was said in; a moment's date is the browser's own formatting.
  el.innerHTML = `
    <h2 tabindex="-1">${esc(word("View_Notices"))}</h2>
    <p class="view-sub">${esc(word("Notices_Lead"))}</p>
    <div class="actions-row">
      ${pending.length > 1 ? `<button type="button" class="btn small" data-action="notice-ack-all">${esc(word("Notices_AcknowledgeAll"))}</button>` : ""}
      <button type="button" class="btn small" data-action="notice-history">${esc(S.noticesHistory ? word("Notices_HideHistory") : word("Notices_ShowHistory"))}</button>
    </div>
    ${notices.length === 0
      ? `<div class="card empty"><span class="big" aria-hidden="true">✅</span>${esc(S.noticesHistory ? word("Notices_NoneEver") : word("Notices_NoneWaiting"))}</div>`
      : `<div class="card notice-list">${notices.map(notice => `
          <div class="notice${notice.acknowledgedAt ? " done" : ""}">
            <span class="text"><span class="message"${saidIn(notice.language)}>${esc(notice.message)}</span>
              <span class="subtle" title="${esc(fmtWhen(notice.raisedAt))}">· ${esc(word("Notices_Raised", rel(notice.raisedAt)))}
              ${notice.acknowledgedAt ? `· ${esc(word("Notices_AcknowledgedAgo", rel(notice.acknowledgedAt)))}` : ""}</span></span>
            ${!notice.acknowledgedAt && notice.key?.startsWith("staging-retirable:")
              ? `<button type="button" class="btn small" data-action="retire-staging" data-key="${esc(notice.key)}">${esc(word("Notices_RetireStaging"))}</button>` : ""}
            ${!notice.acknowledgedAt && notice.key?.startsWith("restore-unfinished:")
              ? `<button type="button" class="btn small" data-action="resume-run" data-run="${esc(notice.key.slice("restore-unfinished:".length))}">${esc(word("Notices_RestoreWhatIsLeft"))}</button>` : ""}
            ${!notice.acknowledgedAt && notice.key?.startsWith("format-upgradable:")
              ? `<button type="button" class="btn small" data-action="upgrade-format" data-key="${esc(notice.key)}">${esc(word("Notices_UpgradeFormat"))}</button>` : ""}
            ${!notice.acknowledgedAt && S.signedInRole === "Owner" && notice.key?.startsWith("replica-claimed:")
              ? `<button type="button" class="btn small" data-action="claim-ack-open" data-repository="${esc(notice.key.slice("replica-claimed:".length))}">${esc(word("Notices_AcknowledgeClaim"))}</button>` : ""}
            ${notice.namesWithheld > 0 && notice.setId
              ? `<button type="button" class="btn small" data-action="notice-names" data-id="${esc(notice.id)}" data-set="${esc(notice.setId)}">${esc(word("Notices_ShowFiles"))}</button>` : ""}
            ${notice.acknowledgedAt ? "" : `<button type="button" class="btn small" data-action="notice-ack" data-id="${esc(notice.id)}">${esc(word("Notices_Acknowledge"))}</button>`}
          </div>`).join("")}</div>`}`;
}

/* ----- maintenance ----- */

/* ----- diagnostics ----- */

// The seventh view (ADR-0043 §6, FR-SVC-010). It reads the service's in-memory
// ring through the contract like every other view, on the existing poll rather
// than a second SSE stream: a log a person is watching is being read at human
// speed, and a stream would be a second push channel to keep honest for no gain.
//
// The level control is here rather than withheld. The console runs on loopback,
// so it is a local caller and set_log_level is permitted to it (ADR-0028 §6);
// the change does not persist, so a level somebody raised and forgot goes back
// on the next restart rather than becoming a machine that has been at trace for
// eight months.

const LOG_LEVELS = ["trace", "debug", "information", "warning", "error", "critical", "none"];

// What the DOM will hold. The ring is the service's memory; this is the
// browser's, and an unbounded one would turn a busy service into a tab that
// eventually stops responding.
const LOG_RECORDS_KEPT = 500;

async function refreshDiagnostics() {
  const diagnostics = await run({ command: "get_diagnostics" });
  if (diagnostics?.result === "diagnostics") S.diagnostics = diagnostics;

  const page = await run({
    command: "read_log",
    sinceSequence: S.logCursor,
    maxRecords: 200,
    minimumLevel: S.logLevelFilter || null,
  });

  if (page?.result === "log_records") {
    if (page.dropped) S.logDropped = true;
    S.logRecords = [...S.logRecords, ...page.records].slice(-LOG_RECORDS_KEPT);
    S.logCursor = page.nextSequence;
  }

  if (S.view === "diagnostics") renderDiagnostics();
}

// Words said in parts, each part marked with the language it is said in where
// that is not the page's words'.
function partsHtml(parts) {
  return parts.map(part => {
    const mark = saidIn(part.language);
    return mark ? `<span${mark}>${esc(part.text)}</span>` : esc(part.text);
  }).join("");
}

// What the service said in its parts, or, from a service that sent the words
// alone, all of them as of a language not known.
function saidHtml(text, parts) {
  return parts == null ? `<span${saidIn(null)}>${esc(text)}</span>` : partsHtml(parts);
}

// A set's warning is said in the request's language and may quote what a
// destination's ledger kept, in the language that was said in (ADR-0238
// Amendment 8). A service before 1.124 sends the two as one line.
function warningHtml(status, warning, i) {
  return saidHtml(warning, status.warningParts?.[i]);
}

// Each line of a sync's, a retention pass's or a deletion's answer, as a
// report draws it. A line is said in the request's language and may quote
// what a destination's ledger kept, in the language that was said in
// (ADR-0238 Amendment 9). A service before 1.125 sends each line alone.
function linesSaid(answer) {
  return (answer?.lines ?? []).map((line, i) => ({ html: saidHtml(line, answer.lineParts?.[i]) }));
}

// A record's template is the log's own, in English, and what fills its holes
// names no language, as an exception's message names none (ADR-0238
// Amendment 6). A service before 1.122 sends the two as one line, its
// exception with them.
function logMessageHtml(record) {
  return saidHtml(record.message, record.parts);
}

function drawDiagnostics() {
  const el = document.getElementById("view-diagnostics");
  const d = S.diagnostics;
  const categories = Object.entries(d?.categoryLevels ?? {});

  el.innerHTML = `
    <h2 tabindex="-1">${esc(word("View_Diagnostics"))}</h2>
    <p class="view-sub">${esc(word("Diagnostics_Lead"))}</p>
    <div class="grid cols-2">

      <div class="card">
        <h3>${ico("🎚")} ${esc(word("Diagnostics_LevelHeading"))}</h3>
        <p class="sub">${wordHtml("Diagnostics_LevelLead", "<code>config.json</code>")}</p>
        <label class="field" for="diag-level">${esc(word("Diagnostics_DefaultLevel"))}</label>
        <select id="diag-level">
          ${LOG_LEVELS.map(name => `<option${name === (d?.defaultLevel ?? "") ? " selected" : ""}>${esc(name)}</option>`).join("")}
        </select>
        <label class="field" for="diag-category">${esc(word("Diagnostics_CategoryOverride"))} <span class="sub">${esc(word("Diagnostics_CategoryOptional"))}</span></label>
        <input id="diag-category" type="text" placeholder="FallbackPlan.Repository">
        <div class="actions-row"><button type="button" class="btn" data-action="set-log-level">${esc(word("Diagnostics_Apply"))}</button></div>
        ${categories.length === 0 ? "" : `
          <p class="sub">${wordHtml("Diagnostics_InForce", fmtList(categories.map(([k, v]) => `<code>${esc(k)}</code> ${said("→", word("Diagnostics_At"))} ${esc(v)}`)))}</p>`}
      </div>

      <div class="card">
        <h3>${ico("📦")} ${esc(word("Diagnostics_WhereHeading"))}</h3>
        ${d ? `
          <div class="table-wrap"><table class="data"><tbody>
            <tr><th scope="row">${esc(word("Diagnostics_DurableFile"))}</th><td>${esc(d.durableSink
              ? counted(d.retainFiles, "Diagnostics_DurableKept", d.retainFiles, fmtBytes(d.maximumFileBytes))
              : word("Diagnostics_DurableNone"))}</td></tr>
            <tr><th scope="row">${esc(word("Diagnostics_Ring"))}</th><td>${esc(counted(d.ringCapacity, "Diagnostics_RingHolds",
              d.ringCapacity, d.oldestSequence, d.nextSequence))}</td></tr>
          </tbody></table></div>
          <p class="sub">${esc(word("Diagnostics_NoFilePath"))}</p>`
        : `<p class="sub">${esc(word("Diagnostics_Waiting"))}</p>`}
      </div>

      <div class="card">
        <h3>${ico("🧰")} ${esc(word("Diagnostics_BundleHeading"))}</h3>
        <p class="sub">${esc(word("Diagnostics_BundleLead"))}</p>
        <label class="check-row"><input type="checkbox" id="diag-bundle-paths"${S.bundlePaths ? " checked" : ""}> ${esc(word("Diagnostics_IncludePaths"))}</label>
        <ul class="warnings" id="diag-bundle-warning"${S.bundlePaths ? "" : " hidden"}>
          <li>${esc(word("Diagnostics_PathsWarning"))}</li>
        </ul>
        <div class="actions-row"><button type="button" class="btn" data-action="export-diagnostics">${esc(word("Diagnostics_Download"))}</button></div>
      </div>

      <div class="card records">
        <h3>${ico("📜")} ${esc(word("Diagnostics_RecordsHeading"))}</h3>
        <div class="actions-row">
          <label class="field" for="diag-filter">${esc(word("Diagnostics_Show"))}</label>
          <select id="diag-filter">
            <option value=""${S.logLevelFilter === "" ? " selected" : ""}>${esc(word("Diagnostics_Everything"))}</option>
            ${LOG_LEVELS.slice(0, -1).map(name =>
              `<option value="${esc(name)}"${S.logLevelFilter === name ? " selected" : ""}>${esc(word("Diagnostics_AndAbove", name))}</option>`).join("")}
          </select>
          <button type="button" class="btn" data-action="clear-log">${esc(word("Diagnostics_Clear"))}</button>
        </div>
        ${S.logDropped ? `<p class="sub dropped">${wordHtml("Diagnostics_Dropped", "<code>ring_capacity</code>")}</p>` : ""}
        ${S.logRecords.length === 0
          ? `<p class="sub">${esc(word("Diagnostics_NothingYet"))}</p>`
          : `<div class="table-wrap"><table class="data"><thead><tr><th>#</th><th>${esc(word("Diagnostics_ColumnWhen"))}</th>
              <th>${esc(word("Diagnostics_ColumnLevel"))}</th><th>${esc(word("Diagnostics_ColumnEvent"))}</th>
              <th>${esc(word("Diagnostics_ColumnCategory"))}</th><th>${esc(word("Diagnostics_ColumnMessage"))}</th></tr></thead><tbody>
              ${S.logRecords.slice().reverse().map(r => `
                <tr class="lvl-${esc(r.level)}">
                  <td>${esc(String(r.sequence))}</td>
                  <td>${esc(new Date(r.timestampUnixMilliseconds).toLocaleTimeString())}</td>
                  <td>${esc(r.level)}</td>
                  <td>${esc(String(r.eventId))}</td>
                  <td><code>${esc(r.category)}</code></td>
                  <td>${logMessageHtml(r)}${r.exceptionType ? `<br><span class="sub">${esc(r.exceptionType)}: <span${saidIn(null)}>${esc(r.exceptionMessage ?? "")}</span></span>` : ""}</td>
                </tr>`).join("")}
             </tbody></table></div>`}
      </div>

    </div>`;

  document.getElementById("diag-bundle-paths").addEventListener("change", event => {
    // The consequence is shown the moment the box is ticked, before anything
    // is asked of the service (architecture 10 §4).
    S.bundlePaths = event.target.checked;
    document.getElementById("diag-bundle-warning").hidden = !S.bundlePaths;
  });

  document.getElementById("diag-filter").addEventListener("change", event => {
    // A different filter is a different question, so the answer starts over
    // rather than mixing two level sets in one table.
    S.logLevelFilter = event.target.value;
    S.logRecords = [];
    S.logCursor = 0;
    S.logDropped = false;
    refreshDiagnostics();
  });
}

function drawMaintenance() {
  const el = document.getElementById("view-maintenance");
  const destinationOptions = [...new Set(S.sets.flatMap(s => s.destinations ?? []))];

  el.innerHTML = `
    <h2 tabindex="-1">${esc(word("View_Maintenance"))}</h2>
    <p class="view-sub">${esc(word("Maintenance_Lead"))}</p>
    <div class="grid cols-2">

      <div class="card" role="group" aria-labelledby="mt-verify-said">
        <h3 id="mt-verify-said">${ico("🔍")} ${esc(word("Maintenance_VerifyHeading"))}</h3>
        <p class="sub">${esc(word("Maintenance_VerifyLead"))}</p>
        <label class="field" for="verify-level">${esc(word("Maintenance_Depth"))}</label>
        <select id="verify-level">
          <option value="locator">${esc(word("Maintenance_DepthLocator", "locator"))}</option>
          <option value="digest" selected>${esc(word("Maintenance_DepthDigest", "digest"))}</option>
          <option value="records">${esc(word("Maintenance_DepthRecords", "records"))}</option>
        </select>
        <div class="actions-row">
          <button type="button" class="btn" data-action="verify">${esc(word("Maintenance_Verify"))}</button>
          <button type="button" class="btn" data-action="check">${esc(word("Maintenance_Check"))}</button>
        </div>
      </div>

      <div class="card" role="group" aria-labelledby="mt-verify-destination-said">
        <h3 id="mt-verify-destination-said">${ico("🎯")} ${esc(word("Maintenance_DestinationHeading"))}</h3>
        <p class="sub">${esc(word("Maintenance_DestinationLead"))}</p>
        <label class="field" for="vd-set">${esc(word("Maintenance_Set"))}</label>
        <select id="vd-set"><option value="">${esc(word("Maintenance_EverySet"))}</option>${S.sets.map(s => `<option>${esc(s.name)}</option>`).join("")}</select>
        <label class="field" for="vd-dest">${esc(word("Maintenance_Destination"))}</label>
        <select id="vd-dest"><option value="">${esc(word("Maintenance_EveryDestination"))}</option>${destinationOptions.map(d => `<option>${esc(d)}</option>`).join("")}</select>
        <div class="field" id="vd-depth-said">${esc(word("Maintenance_Depth"))}</div>
        <div class="radio-row" role="radiogroup" aria-labelledby="vd-depth-said">
          <label><input type="radio" name="vd-depth" value="probe"> ${esc(word("Maintenance_DepthProbe", "probe"))}</label>
          <label><input type="radio" name="vd-depth" value="sample" checked> ${esc(word("Maintenance_DepthSample", "sample"))}</label>
          <label><input type="radio" name="vd-depth" value="full"> ${esc(word("Maintenance_DepthFull", "full"))}</label>
        </div>
        <div class="actions-row"><button type="button" class="btn" data-action="verify-destination">${esc(word("Maintenance_Run"))}</button></div>
      </div>

      <div class="card" role="group" aria-labelledby="mt-sync-said">
        <h3 id="mt-sync-said">${ico("⇄")} ${esc(word("Maintenance_SyncHeading"))}</h3>
        <p class="sub">${esc(word("Maintenance_SyncLead"))}</p>
        <label class="field" for="sync-set">${esc(word("Maintenance_Set"))}</label>
        <select id="sync-set"><option value="">${esc(word("Maintenance_EverySet"))}</option>${S.sets.map(s => `<option>${esc(s.name)}</option>`).join("")}</select>
        <label class="field" for="sync-dest">${esc(word("Maintenance_Destination"))}</label>
        <select id="sync-dest"><option value="">${esc(word("Maintenance_EveryDestination"))}</option>${destinationOptions.map(d => `<option>${esc(d)}</option>`).join("")}</select>
        <div class="actions-row"><button type="button" class="btn" data-action="sync-explicit">${esc(word("Maintenance_SyncNow"))}</button></div>
      </div>

      <div class="card" role="group" aria-labelledby="mt-retention-said">
        <h3 id="mt-retention-said">${ico("🗓")} ${esc(word("Maintenance_RetentionHeading"))}</h3>
        <p class="sub">${esc(word("Maintenance_RetentionLead"))}</p>
        <div class="actions-row">
          <button type="button" class="btn" data-action="retention-dry">${esc(word("Maintenance_DryRun"))}</button>
          <button type="button" class="btn danger" data-action="retention-apply">${esc(word("Maintenance_Apply"))}</button>
        </div>
      </div>

      <div class="card">
        <h3>${ico("ℹ️")} ${esc(word("Maintenance_ServiceHeading"))}</h3>
        ${S.desc ? `
          <div class="table-wrap"><table class="data"><tbody>
            <tr><th scope="row">${esc(word("Maintenance_Machine"))}</th><td><b>${esc(S.desc.machineName)}</b></td></tr>
            <tr><th scope="row">${esc(word("Maintenance_ServiceVersion"))}</th><td>${esc(S.desc.serviceVersion)}</td></tr>
            <tr><th scope="row">${esc(word("Maintenance_Contract"))}</th><td>${esc(S.desc.contractVersion)}</td></tr>
            <tr><th scope="row">${esc(word("Maintenance_StateDirectory"))}</th><td class="mono">${esc(S.desc.stateDirectory)}</td></tr>
            <tr><th scope="row">${esc(word("Maintenance_RemoteBinding"))}</th><td>${S.desc.remoteBindingEnabled
              ? badge({ cls: "accent", icon: "◉" }, word("Maintenance_BindingEnabled"))
              : badge({ cls: "", icon: "○" }, word("Maintenance_BindingOff"))}</td></tr>
            <tr><th scope="row">${esc(word("Maintenance_ActiveJobs"))}</th><td>${fmtCount(S.desc.activeJobs)}</td></tr>
          </tbody></table></div>` : `<p class="sub">${esc(word("Maintenance_Describing"))}</p>`}
        <div class="actions-row">
          <button type="button" class="btn small" data-action="show-config">${esc(word("Maintenance_ViewConfiguration"))}</button>
          ${S.signedInRole === "Owner"
            ? `<button type="button" class="btn small danger" data-action="restart-service">${ico("↻")} ${esc(word("Maintenance_Restart"))}</button>`
            : ""}
        </div>
      </div>

      <div class="card" id="receipts-card"></div>

      <div class="card" id="restore-receipts-card"></div>

    </div>`;
  renderReceiptsCard();
  renderRestoreReceiptsCard();
}

// The Receipts card (contract 1.33): every fact is what the peer signed,
// and the status is the service's own verdict on the signature over the
// bytes on disk now — three states, rendered distinctly, never derived on
// the page from the absence of a problem. Not yet fetched is not empty.
/** How many receipts the card asks the service to read (contract 1.35's limit). */
const RECEIPTS_SHOWN = 50;

/** How many restore receipts the card asks the service for (contract 1.73). */
const RESTORE_RECEIPTS_SHOWN = 50;

/** How many of a receipt's files not restored the dialog asks the service for (contract 1.75). */
const RESTORE_RECEIPT_FILES_SHOWN = 200;

// What each restore the service kept a receipt for did (ADR-0125): its
// outcome, what became of its files and where it wrote them. A receipt the
// service could not read says so, rather than reading as a run that restored
// nothing. Not yet fetched is not empty.
function drawRestoreReceiptsCard() {
  const el = document.getElementById("restore-receipts-card");
  if (!el) return;

  const files = row => {
    const among = [
      row.foundInPlace ? counted(row.foundInPlace, "Restores_FoundInPlace", fmtCount(row.foundInPlace)) : "",
      row.resumedWithin ? counted(row.resumedWithin, "Restores_ResumedWithin", fmtCount(row.resumedWithin)) : "",
    ].filter(Boolean);
    const restored = among.length
      ? counted(row.restored, "Restores_RestoredAmong", fmtCount(row.restored), fmtList(among))
      : counted(row.restored, "Restores_Restored", fmtCount(row.restored));
    const counts = [restored, counted(row.skipped, "Restores_Skipped", fmtCount(row.skipped)),
      counted(row.failed, "Restores_Failed", fmtCount(row.failed))];
    if (row.degraded) counts.push(counted(row.degraded, "Restores_Degraded", fmtCount(row.degraded)));
    const all = fmtList(counts);
    // Apart from the counts, as the command line says it (ADR-0194 Amendment 2).
    const earlier = row.earlierVersions
      ? word("Restores_Then", all, counted(row.earlierVersions, "Restores_Earlier", fmtCount(row.earlierVersions)))
      : all;
    // What the run read, as its receipt kept it (ADR-0075 Amendment 7); a
    // receipt that kept none says nothing, which is not nothing read.
    if (row.readBytes == null) return earlier;
    // How much of it each other copy gave (ADR-0075 Amendment 9); the store
    // the run restored from gave the rest.
    const served = (row.readFrom ?? []).map((copy, at) => at === 0
      ? word("Restores_ReadOfItFrom", fmtBytes(copy.readBytes), copy.name)
      : word("Restores_ReadFrom", fmtBytes(copy.readBytes), copy.name));
    return word("Restores_Then", earlier, fmtList([word("Restores_Read", fmtBytes(row.readBytes)), ...served]));
  };
  // What the run as a whole achieved, in the words for each the service
  // gives, and one from a newer service as it came.
  const outcome = row => {
    switch (row.outcome) {
      case "complete": return word("RestoreOutcome_Complete");
      case "partial": return word("RestoreOutcome_Partial");
      case "failed": return word("RestoreOutcome_Failed");
      case "cancelled": return word("RestoreOutcome_Cancelled");
      default: return row.outcome ?? "—";
    }
  };
  // Which files a run did not restore are the backup's file names, so they
  // are offered only where the receipt records the set whose passphrase
  // shows them (ADR-0127), and only where there is something to show.
  const notRestored = row => row.setId && (row.failed || row.skipped || row.degraded)
    ? ` <button type="button" class="btn small" data-action="restore-receipt-files"
          data-run="${esc(row.run)}" data-set-id="${esc(row.setId)}">${esc(word("Restores_NotRestored"))}</button>`
    : "";
  // Any receipt, one that will not read too, is the person's to let go
  // (ADR-0140), once they confirm which run's it is.
  const letGo = row => `<button type="button" class="btn small" data-action="forget-receipt"
      data-run="${esc(row.run)}">${esc(word("Restores_LetGo"))}</button>`;
  // Every one kept, those not shown among them, can go at once (ADR-0163).
  const letAllGo = S.restoreReceipts?.length && S.restoreReceiptsTotal > 1
    ? `<div class="actions-row">
        <button type="button" class="btn small" data-action="forget-all-receipts">${esc(word("Restores_LetAllGo"))}</button>
      </div>`
    : "";

  let body;
  if (S.restoreReceipts === null) {
    body = `<p class="sub">${esc(word("Restores_Reading"))}</p>`;
  } else if (S.restoreReceipts.length === 0) {
    body = `<p class="sub">${esc(word("Restores_None"))}</p>`;
  } else {
    body = `
      <div class="table-wrap"><table class="data">
        <thead><tr><th>${esc(word("Restores_ColumnEnded"))}</th><th>${esc(word("Restores_ColumnRun"))}</th>
          <th>${esc(word("Restores_ColumnSet"))}</th><th>${esc(word("Restores_ColumnOutcome"))}</th>
          <th>${esc(word("Restores_ColumnFiles"))}</th><th>${esc(word("Restores_ColumnWrittenTo"))}</th>
          <th aria-label="${esc(word("Restores_ColumnActions"))}"></th></tr></thead>
        <tbody>${S.restoreReceipts.map(row => row.problem ? `
          <tr>
            <td>—</td>
            <td class="mono">${esc(row.run)}</td>
            <td>—</td>
            <td>${badge({ cls: "warn", icon: "?" }, word("Restores_Unreadable"))}</td>
            <td colspan="2">${esc(row.problem)}</td>
            <td>${letGo(row)}</td>
          </tr>` : `
          <tr>
            <td>${esc(fmtWhen(row.endedAt))}</td>
            <td class="mono">${esc(row.run)}</td>
            <td>${esc(row.set ?? "—")}</td>
            <td>${esc(outcome(row))}</td>
            <td>${esc(files(row))}${notRestored(row)}</td>
            <td class="mono detail">${esc(row.writtenTo)}</td>
            <td>${letGo(row)}</td>
          </tr>`).join("")}
        </tbody>
      </table></div>`;
  }

  const shown = S.restoreReceipts === null || S.restoreReceipts.length === 0
    || S.restoreReceiptsTotal <= S.restoreReceipts.length
    ? ""
    : ` ${counted(S.restoreReceiptsTotal, "Restores_Showing", fmtCount(S.restoreReceipts.length), fmtCount(S.restoreReceiptsTotal))}`;

  el.innerHTML = `
    <h3>${ico("📥")} ${esc(word("Restores_Heading"))}</h3>
    <p class="sub">${esc(word("Restores_Lead") + shown)}</p>
    ${body}
    ${letAllGo}`;
}

function drawReceiptsCard() {
  const el = document.getElementById("receipts-card");
  if (!el) return;

  const status = row => {
    switch (row.status) {
      case "verified": return badge({ cls: "ok", icon: "✓" }, word("ReceiptStatus_Verified"));
      case "signature-invalid": return badge({ cls: "bad", icon: "✗" }, word("ReceiptStatus_SignatureInvalid"));
      case "unreadable": return badge({ cls: "warn", icon: "?" }, word("ReceiptStatus_Unreadable"));
      default: return badge({ cls: "", icon: "·" }, row.status ?? word("ReceiptStatus_Unknown"));
    }
  };
  const summary = row => {
    if (row.status === "unreadable") return row.problem ?? word("Receipts_NotRead");
    if (row.kind === "deletion") {
      return row.notHeld
        ? counted(row.deletedCount, "Receipts_DeletedNotHeld", fmtCount(row.deletedCount), fmtCount(row.notHeld))
        : counted(row.deletedCount, "Receipts_Deleted", fmtCount(row.deletedCount));
    }
    return counted(row.heldObjects, "Receipts_Held", fmtCount(row.committedCount), fmtCount(row.heldObjects), fmtBytes(row.heldBytes));
  };
  // The kind and the role in the words for each the service gives, and one
  // from a newer service as it came.
  const kind = row => row.kind === "deletion" ? word("ReceiptKind_Deletion")
    : row.kind === "replication" ? word("ReceiptKind_Replication") : row.kind;
  const role = row => row.role === "destination" ? word("ReceiptRole_Destination")
    : row.role === "commander" ? word("ReceiptRole_Commander") : row.role;
  const where = row => row.set
    ? `${esc(row.set)} ${said("→", word("Receipts_To"))} ${esc(row.destination ?? "?")}`
    : `<span class="mono">${esc((row.repositoryId ?? "").slice(0, 12) || "—")}</span>`;

  let body;
  if (S.receipts === null) {
    body = `<p class="sub">${esc(word("Receipts_Reading"))}</p>`;
  } else if (S.receipts.length === 0) {
    body = `<p class="sub">${esc(word("Receipts_None"))}</p>`;
  } else {
    body = `
      <div class="table-wrap"><table class="data">
        <thead><tr><th>${esc(word("Receipts_ColumnWhen"))}</th><th>${esc(word("Receipts_ColumnKind"))}</th>
          <th>${wordHtml("Receipts_ColumnWhere", said("→", word("Receipts_To")))}</th><th>${esc(word("Receipts_ColumnRole"))}</th>
          <th>${esc(word("Receipts_ColumnSummary"))}</th><th>${esc(word("Receipts_ColumnStatus"))}</th></tr></thead>
        <tbody>${S.receipts.map(row => `
          <tr>
            <td>${esc(fmtWhen(row.issuedAt ?? row.filedAt))}</td>
            <td>${esc(kind(row))}</td>
            <td>${where(row)}</td>
            <td>${esc(role(row))}</td>
            <td>${esc(summary(row))}</td>
            <td>${status(row)}</td>
          </tr>`).join("")}
        </tbody>
      </table></div>`;
  }

  // The total is counted from file names across the whole pile and the rows
  // are the newest few that were actually read, so saying which is which is
  // also what makes the retention sweep (NFR-OPS-008) visible. A service
  // older than contract 1.35 sends no total, and then there is nothing
  // honest to say about the rest.
  const shown = S.receipts === null || S.receipts.length === 0 || S.receiptsTotal <= S.receipts.length
    ? ""
    : ` ${counted(S.receiptsTotal, "Receipts_Showing", fmtCount(S.receipts.length), fmtCount(S.receiptsTotal))}`;

  el.innerHTML = `
    <h3>${ico("🧾")} ${esc(word("Receipts_Heading"))}</h3>
    <p class="sub">${esc(word("Receipts_Lead") + shown)}</p>
    ${body}`;
}

/* ---------------------------------------------------------------- dialogs */

const dialog = document.getElementById("dialog");

function openDialog(html) {
  dialog.classList.remove("wizard"); // the new-set wizard's fixed size is its own
  dialog.innerHTML = html;
  // The dialog is named by the element index.html points it at (WCAG 4.1.2),
  // and every dialog this console opens leads with its title.
  const title = dialog.querySelector("h1, h2, h3, h4, h5, h6");
  if (title) title.id = "dialog-title";
  if (!dialog.open) dialog.showModal();
  else regainFocus();
  // Drawing the dialog takes out the toasts it held; they go back in.
  placeToasts();
}

function closeDialog() {
  dialog.close();
  placeToasts();
  dialog.innerHTML = "";
  dialog.classList.remove("wide", "wizard");
  E = null;
  A = null; // an adoption's passphrase, held from its preview to its confirmation, dies here
  endSourceScans(); // a walk for an editor that no longer exists stops now, not in ten minutes
  if (W) {
    // The wizard's server-side source handle is released best-effort; the
    // idle sweep reclaims it anyway if this never lands. The passphrase
    // lives only in W and dies here.
    if (W.source) run({ command: "close_restore_source", sourceId: W.source.sourceId });
    W = null;
  }
  // A look at a backup's files ends with its dialog: the source the
  // passphrase unlocked for it closes, and the next look asks again.
  if (B) { run({ command: "close_restore_source", sourceId: B.source }); B = null; }
  if (G) { const pending = G; G = null; pending.resolve(null); }
  regainFocus();
}

// A shown dialog is modal: its own buttons are the only exits. The browser's
// Escape would close the native element while bypassing closeDialog()'s
// teardown — leaking the draft, the restore wizard and its server-side
// source handle — and a backdrop click discards mid-edit state by accident.
dialog.addEventListener("cancel", event => event.preventDefault());

// A report is marked whole: its title and lead are the page's words, and the
// lines under them the service's, said as they came.
// A line is text, or markup its caller made where part of it is marked.
function reportDialog(title, lines, sub) {
  const shown = (lines ?? []).map(line => line?.html ?? esc(line)).join("\n");
  openDialog(`
    <div id="report"${inWords()}>
    <h3>${esc(title)}</h3>
    ${sub ? `<p class="dlg-sub">${esc(sub)}</p>` : ""}
    <pre class="report">${shown || esc(word("Report_Nothing"))}</pre>
    <div class="dlg-actions"><button type="button" class="btn primary" data-action="close-dialog">${esc(word("Report_Close"))}</button></div>
    </div>`);
}

/* ----- the set-change comparison, shared by the preview and the confirm step ----- */

function comparisonReport(result) {
  const buckets = [
    [count => counted(count, "Compare_New", count), result.new],
    [count => counted(count, "Compare_Updated", count), result.updated],
    [count => counted(count, "Compare_MetadataOnly", count), result.metadataOnly],
    [count => counted(count, "Compare_Moved", count), result.moved],
    [count => counted(count, "Compare_Deleted", count), result.deleted, "withheld"],
    [count => counted(count, "Compare_NoLongerIncluded", count), result.noLongerIncluded, "withheld"],
  ].filter(([, bucket]) => bucket.count > 0);

  const baseline = result.baselineSnapshotId
    ? word("Compare_Baseline", result.unchanged)
    : word("Compare_Never");
  // A deleted file, and one the rules stop capturing, is named by the
  // backup alone: without the passphrase the service counts them and keeps
  // their names back (FR-WOR-007), and the report says so rather than
  // pretending to show a sample.
  const detail = buckets.map(([said, bucket, named]) => {
    if (named && result.namesWithheld) return word("Compare_Withheld", said(bucket.count));
    const unshown = bucket.count - bucket.sample.length;
    const more = unshown > 0 ? `\n  ${counted(unshown, "Compare_More", unshown)}` : "";
    return `${said(bucket.count)}\n` + bucket.sample.map(path => `  ${path}`).join("\n") + more;
  }).join("\n");
  const summary = buckets.length === 0 ? word("Compare_NothingElse", baseline) : baseline;

  return {
    summary: result.failures > 0 ? counted(result.failures, "Compare_Unreadable", result.failures, summary) : summary,
    detail,
  };
}

/* ----- the completed-job report (ADR-0050) ----- */

function jobChangesReport(result) {
  // The comparisonReport idiom over the run diff's coarser buckets: counts
  // are exact, samples bounded, and the report says when it shows a sample.
  const buckets = [
    [count => counted(count, "JobChanges_New", fmtCount(count)), result.new],
    [count => counted(count, "JobChanges_Changed", fmtCount(count)), result.changed],
    [count => counted(count, "JobChanges_Removed", fmtCount(count)), result.removed],
  ].filter(([, bucket]) => bucket.count > 0);

  const baseline = result.baselineSnapshotId
    ? counted(result.unchanged, "JobChanges_Baseline", fmtCount(result.unchanged))
    : word("JobChanges_First");
  const detail = buckets.map(([said, bucket]) => {
    const unshown = bucket.count - bucket.sample.length;
    const more = unshown > 0 ? `\n  ${counted(unshown, "JobChanges_More", fmtCount(unshown))}` : "";
    return `${said(bucket.count)}\n` + bucket.sample.map(path => `  ${path}`).join("\n") + more;
  }).join("\n");

  return {
    summary: buckets.length === 0 ? word("JobChanges_NothingElse", baseline) : baseline,
    detail,
  };
}

// A line is a string from the words, or the service's detail with the
// language it was said in, which the report marks (ADR-0238 Amendment 3).
function jobReport(job, snapshot) {
  const lines = [];

  // Duration from the row's own two timestamps — started, and the terminal
  // transition that settled it.
  const tookMs = Math.max(0, (job.updatedAt ?? 0) - (job.startedAt ?? 0));
  const took = tookMs >= 3_600_000 ? word("Span_Hours", fmtDecimals(tookMs / 3_600_000, 1))
    : tookMs >= 60_000 ? word("Span_Minutes", fmtCount(Math.round(tookMs / 60_000)))
    : word("Span_Seconds", fmtCount(Math.max(1, Math.round(tookMs / 1000))));
  lines.push(word("JobRun_Took", took));

  if (job.filesDone == null && job.filesSeen == null) {
    // A row from before the run record existed (pre-1.22): only its detail
    // line survives, so say that rather than rendering invented zeroes.
    lines.push(job.detail != null ? { said: job.detail, language: job.detailLanguage } : word("JobRun_NoRecord"));
    lines.push(word("JobRun_Predates"));
  } else {
    lines.push(job.totalFiles != null
      ? counted(job.filesDone, "JobRun_CapturedOf", fmtCount(job.filesDone), fmtCount(job.totalFiles))
      : counted(job.filesDone, "JobRun_Captured", fmtCount(job.filesDone)));
    lines.push(counted(job.filesReused, "JobRun_Reused", fmtCount(job.filesReused)));
    if ((job.filesFailed ?? 0) > 0) lines.push(counted(job.filesFailed, "JobRun_Unreadable", fmtCount(job.filesFailed)));
    lines.push(word("JobRun_Read", fmtBytes(job.bytesSeen ?? 0), fmtBytes(job.bytesStored ?? 0)));
  }

  if (snapshot) {
    lines.push("");
    lines.push(word("JobRun_Snapshot", snapshot.snapshotId.slice(0, 16),
      counted(snapshot.files, "JobRun_Files", fmtCount(snapshot.files)),
      snapshot.captureStatus === 2 ? word("JobRun_Partial") : word("JobRun_Complete")));
    for (const line of snapshot.destinations ?? []) lines.push(`  ${line}`);
  } else if (job.snapshotId) {
    lines.push("");
    lines.push(word("JobRun_SnapshotUnlisted", job.snapshotId.slice(0, 16)));
  } else {
    lines.push("");
    lines.push(word("JobRun_NoSnapshot"));
  }

  return lines;
}

// Step two of the material-edit save (ADR-0038): the editor stays in the
// dialog, hidden, so Back loses nothing; only the Apply here performs the
// upsert. Rendered even when the comparison failed — the operator may be
// pointing at a drive that is not mounted yet — but then it says so
// instead of pretending to know the consequences. And rendered before the
// comparison arrives ({ comparing: true }): the walk fills the panel in
// from the background, because Apply must never wait on it — the service
// runs its own rescan job after a material save regardless.
function renderSetSaveConfirm(saved, preview, previewError, { comparing = false } = {}) {
  document.getElementById("set-confirm")?.remove();
  const beneath = document.getElementById("set-summary") ?? document.getElementById("set-editor");
  if (beneath) beneath.hidden = true;

  const savedRoots = rootsOf(saved);
  const draftRoots = (E.pendingSave?.roots ?? []).map(root => root.path);
  const sortedEqual = (left, right) =>
    JSON.stringify([...left].sort()) === JSON.stringify([...right].sort());
  const rootsChanged = !sortedEqual(savedRoots, draftRoots);
  const draftIncludes = E.pendingSave?.includeRules ?? [];
  const draftExcludes = E.pendingSave?.excludeRules ?? [];

  const edits = [];
  if (rootsChanged) {
    for (const path of draftRoots.filter(root => !savedRoots.includes(root))) edits.push(word("Confirm_FolderAdded", path));
    for (const path of savedRoots.filter(root => !draftRoots.includes(root))) edits.push(word("Confirm_FolderRemoved", path));
  }
  if (!sortedEqual(saved.includeRules ?? [], draftIncludes)) {
    edits.push(word("Confirm_IncludeRules", (saved.includeRules ?? []).length, draftIncludes.length));
  }
  if (!sortedEqual(saved.excludeRules ?? [], draftExcludes)) {
    edits.push(word("Confirm_ExcludeRules", (saved.excludeRules ?? []).length, draftExcludes.length));
  }

  const warnings = [];
  if (rootsChanged) warnings.push(word("Confirm_FoldersChanged"));
  const dropped = preview?.noLongerIncluded.count ?? 0;
  if (dropped > 0) warnings.push(counted(dropped, "Confirm_NoLongerIncluded", dropped));
  if (previewError) warnings.push(word("Confirm_NotCompared", previewError));

  const report = preview ? comparisonReport(preview) : null;
  const dropping = (preview?.noLongerIncluded.count ?? 0) > 0 || rootsChanged;

  const panel = document.createElement("div");
  panel.id = "set-confirm";
  markInWords(panel);
  panel.innerHTML = `
    <h3>${esc(word("Confirm_Title", saved.name))}</h3>
    <p class="dlg-sub">${esc(word("Confirm_Lead"))}</p>
    <pre class="report">${esc(edits.join("\n"))}</pre>
    ${warnings.length ? `<ul class="warnings">${warnings.map(text => `<li>${esc(text)}</li>`).join("")}</ul>` : ""}
    ${report ? `
      <p class="subtle">${esc(report.summary)}</p>
      ${report.detail ? `<pre class="report">${esc(report.detail)}</pre>` : ""}` : comparing ? `
      <p class="subtle">${esc(word("Confirm_Comparing"))}</p>` : ""}
    <div class="dlg-actions">
      <button type="button" class="btn" data-action="set-save-back">${esc(word("Confirm_Back"))}</button>
      <button type="button" class="btn ${dropping ? "danger" : "primary"}" data-action="set-save-apply">${esc(word("Confirm_Apply"))}</button>
    </div>`;
  dialog.append(panel);
  regainFocus();
}

// The actual upsert — reached directly for non-material edits, and only
// through the confirm step's Apply for material ones.
async function applySetUpsert(payload, { material = false } = {}) {
  const result = await run(
    { command: "upsert_backup_set", set: payload }, { errToast: word("Toast_RefusedSet") });
  if (result?.result === "configuration_change") {
    // The service says what the save did. A material edit has queued a
    // backup under the new settings, and a rescan whose finding stands under
    // Notices until that backup completes (ADR-0038 Amendment 2).
    const savedName = payload.name;
    closeDialog();
    reportDialog(word("Saved_Title", savedName), result.lines,
      material ? word("Saved_Queued") : word("Saved_Listed"));
    refreshConfigData(); refreshStatus();
  } else if (result) {
    toast("ok", E.isNew ? word("Toast_Created", payload.name) : word("Toast_Saved", payload.name), { words: true });
    closeDialog();
    refreshConfigData(); refreshStatus();
  }
}

/* ---------------------------------------------------------------- actions */

// A whole number, or null for blank or garbage — the caller decides whether
// garbage deserves a toast before the payload goes anywhere.
function intOrNull(raw) {
  const text = String(raw ?? "").trim();
  if (text === "") return null;
  const value = Number(text);
  return Number.isInteger(value) ? value : null;
}

async function withBusy(button, work) {
  if (button) { button.disabled = true; button.classList.add("busy"); }
  try { await work(); }
  finally {
    if (button) { button.disabled = false; button.classList.remove("busy"); }
    regainFocus();
  }
}

/* -------------------------------------------------- first-run setup (ADR-0044) */

// The one ceremony that runs before anything else works. Three steps —
// what you are about to commit to, the passphrase with its confirmation,
// and the first account — shown INSTEAD of the console rather than in a
// dialog over it, because there is nothing behind it that functions until
// an installation has a passphrase and an owner. There is nothing to save
// but the passphrase (ADR-0060): every archive carries the rest.
let U = null;

// The ONLY shape of U that may reach a trace line. U holds the passphrase and
// its confirmation for the length of steps 2-3, so tracing U itself — or
// anything JSON.stringify would walk into — would put the master key in the
// browser console. This projector derives what a diagnosis needs and nothing
// a screenshot could leak.
function setupView() {
  if (!U) return { u: null };
  return {
    step: U.step, acknowledged: U.acknowledged, busy: U.busy,
    passphraseLength: U.passphrase?.length ?? 0,
    confirmationMatches: U.confirmation === U.passphrase,
    strengthAcceptable: U.strength?.acceptable ?? null,
  };
}

const SETUP_STEPS = [word("Setup_StepWhat"), word("Setup_StepPassphrase"), word("Setup_StepAccount")];

/* ------------------------------------------------------------- sign-in */

function renderSignIn() {
  drawSignIn();
  titlePage();
}

function drawSignIn() {
  const host = document.getElementById("signin");
  if (!host) return;

  // The top bar says who is acting, always, not only after signing in. An
  // action nobody can attribute is the thing this arc exists to end, so the
  // name is on screen rather than a click away.
  const who = document.getElementById("signed-in");
  const out = document.getElementById("sign-out");
  if (who) {
    who.hidden = !S.signedInUser;
    who.textContent = S.signedInUser ?? "";
  }

  if (out) {
    out.hidden = !S.signedInUser;
    out.onclick = signOut;
  }

  // While the setup ceremony is mid-flight it owns the screen — including
  // its own account step — so the sign-in gate stays down until the wizard
  // object is gone. Without this, the moment the passphrase is accepted the
  // service reports users_required and BOTH gates would render.
  if (U) {
    host.hidden = true;
    delete host.dataset.card;
    return;
  }

  if (!S.signInRequired) {
    host.hidden = true;
    delete host.dataset.card;
    if (!S.setupRequired) appEl.hidden = false;
    SI = null;
    return;
  }

  if (!SI) SI = { user: "", busy: false, message: null, refused: false, first: S.setupState === "users_required" };
  appEl.hidden = true;
  host.hidden = false;

  const heading = SI.first ? word("SignIn_First") : word("SignIn_Title");
  const blurb = SI.first
    ? wordHtml("SignIn_FirstBlurb", `<b>${wordHtml("SignIn_Owner")}</b>`)
    : wordHtml("SignIn_Blurb");

  // The card is drawn once for what it asks, and what changes as a person
  // signs in is patched into it: a refusal lands in the alert region the
  // card was drawn with, which a screen reader already knows, rather than
  // arriving with a card drawn again around it (WCAG 4.1.3, ADR-0036
  // Amendment 18).
  if (host.dataset.card !== heading) {
    host.innerHTML = `<div class="gate-card">
      <h1>${esc(heading)}</h1>
      <p class="muted">${blurb}</p>
      <label>${wordHtml("SignIn_AccountName")}<input type="text" id="signin-user" autocomplete="username" value="${esc(SI.user)}"
        aria-describedby="signin-said"></label>
      <label>${wordHtml("SignIn_Password")}<input id="signin-pass" type="password" aria-describedby="signin-said"
        autocomplete="${SI.first ? "new-password" : "current-password"}"></label>
      <div id="signin-said" role="alert"></div>
      <button id="signin-go"></button>
    </div>`;
    host.dataset.card = heading;
    document.getElementById("signin-go")?.addEventListener("click", signInSubmit);
    document.getElementById("signin-user")?.focus();
  }

  const go = document.getElementById("signin-go");
  if (go) { go.disabled = SI.busy; go.textContent = SI.busy ? word("SignIn_Working") : heading; }
  const said = document.getElementById("signin-said");
  if (said) say(said, SI.message ? `<p class="warn">${esc(SI.message)}</p>` : "");
  // The name and password are refused together: the service says which
  // pair it will not take, not which of the two.
  markRefused(document.getElementById("signin-user"), SI.refused);
  markRefused(document.getElementById("signin-pass"), SI.refused);
}

async function signInSubmit() {
  const user = document.getElementById("signin-user")?.value ?? "";
  const field = document.getElementById("signin-pass");
  const password = field?.value ?? "";
  // A password is asked afresh at each attempt, never left in the field once sent.
  if (field) field.value = "";

  SI.user = user;
  SI.busy = true;
  SI.message = null;
  SI.refused = false;
  renderSignIn();

  try {
    if (SI.first) {
      const created = await api({ command: "create_user", name: user, password });
      if (created.result === "error") { SI.message = created.message; SI.refused = true; return; }
    }

    const answered = await api({ command: "login", user, password });
    if (answered.result !== "session") {
      SI.message = answered.message ?? word("SignIn_DidNotWork");
      SI.refused = true;
      return;
    }

    rememberSession(answered.token);
    S.signInRequired = false;
    S.everRefused = false;
    S.signedInUser = answered.user;
    SI = null;
    renderSignIn();
    connectEvents(); // redial the progress stream with the new session
    refreshAll();
    await refreshDesc();
  } catch (failure) {
    SI.message = failure?.message;
  } finally {
    if (SI) { SI.busy = false; renderSignIn(); document.getElementById("signin-user")?.focus(); }
  }
}

async function signOut() {
  try {
    await api({ command: "logout" });
  } catch {
    // A service that cannot be reached cannot revoke, and the session dies
    // with its process anyway. Forgetting it here is the half that matters.
  }

  rememberSession(null);
  S.signedInUser = null;
  S.signedInRole = null;
  S.signInRequired = true;
  disconnectEvents();
  renderSignIn();
}

function renderSetupGate() {
  const host = document.getElementById("setup");
  if (!S.setupRequired) {
    // The account step outlives setup_required: the moment the passphrase
    // is accepted the service reads ready-or-users_required, but the
    // ceremony is not over until the first account exists (or the service
    // says one already does). A live step-3 wizard keeps the gate up.
    if (U && U.step === 3) {
      appEl.hidden = true;
      host.hidden = false;
      setupRender();
      return;
    }

    host.hidden = true;
    appEl.hidden = false;
    U = null;
    return;
  }

  if (!U) U = { step: 1, passphrase: "", confirmation: "", acknowledged: false, strength: null, busy: false,
        passHash: null, setupLines: [],
        account: { user: "", password: "", confirm: "", check: null, hash: null } };
  appEl.hidden = true;
  host.hidden = false;
  trace("renderSetupGate", setupView());
  setupRender();
}

function setupRender() {
  trace("setupRender", setupView());
  // While the ceremony owns the screen, no modal may sit over it — an open
  // dialog makes the whole page inert. Nothing opens one on purpose any
  // more; if a path ever does, heal and say so rather than freeze.
  if (dialog.open) {
    trace("setupRender", "a modal was open over the ceremony — closing it");
    closeDialog();
  }
  const host = document.getElementById("setup");
  const body = [setupStep1, setupStep2, setupStep3][U.step - 1]();
  // The screen is drawn again as its acknowledgement is ticked, and the box
  // keeps the focus it had (WCAG 3.2.2, ADR-0036 Amendment 28).
  keepPlace("setup", () => {
    host.innerHTML = `<div class="gate-card setup-card">
      <div class="rst-steps">${SETUP_STEPS.map((label, index) =>
        `<span class="rst-step ${index + 1 === U.step ? "now" : index + 1 < U.step ? "done" : ""}"${index + 1 === U.step ? ` aria-current="step"` : ""}>${esc(label)}${index + 1 < U.step ? ` ${said("✓", word("Setup_StepDone"))}` : ""}</span>`).join("")}</div>
      ${body}
    </div>`;
  });
  if (U.step === 2) setupApplyStrength();
  if (U.step === 3) setupApplyAccount();
  if (U.step === 2) {
    const field = document.getElementById("setup-pass");
    field?.focus();
  }

  if (U.step === 3) {
    const field = document.getElementById("setup-user");
    field?.focus();
  }

  titlePage();
}

function setupStep1() {
  // The wording IS the feature. Everything here is stated before a
  // passphrase field exists, so nobody types one having skipped it.
  return `
    <h1>${wordHtml("Setup_Title")}</h1>
    <p>${wordHtml("Setup_NotYet")}</p>
    <ul class="setup-facts">
      <li>${wordHtml("Setup_FactKey", `<b>${wordHtml("Setup_FactKeyBold")}</b>`)}</li>
      <li>${wordHtml("Setup_FactStored", `<b>${wordHtml("Setup_FactStoredBold")}</b>`)}</li>
      <li>${wordHtml("Setup_FactChange", `<b>${wordHtml("Setup_FactChangeBold")}</b>`)}</li>
      <li class="setup-danger">${wordHtml("Setup_FactLose", `<b>${wordHtml("Setup_FactLoseBold")}</b>`)}</li>
    </ul>
    <p class="gate-hint">${wordHtml("Setup_WriteItDown")}</p>
    <label class="check-row"><input type="checkbox" id="setup-ack" ${U.acknowledged ? "checked" : ""}
      data-action-change="setup-ack">
      ${wordHtml("Ceremony_Understand")}</label>
    <div class="dlg-actions">
      <button type="button" class="btn danger" data-action="setup-begin"
        ${U.acknowledged ? "" : "disabled"}>${wordHtml("Setup_Choose")}</button>
    </div>`;
}

function setupStep2() {
  return `
    <h1>${wordHtml("Setup_Choose")}</h1>
    <p>${wordHtml("Setup_Rules")}</p>
    <label class="setup-label" for="setup-pass">${wordHtml("Confirming_Passphrase")}</label>
    <input type="password" id="setup-pass" class="setup-field" autocomplete="new-password"
      spellcheck="false" placeholder="${wordHtml("Setup_PassphraseHint")}"
      value="${esc(U.passphrase)}" data-action-input="setup-pass" aria-describedby="setup-found">
    <div id="setup-strength"><div id="setup-meter"></div><div id="setup-found" role="status"></div></div>
    <label class="setup-label" for="setup-confirm">${wordHtml("Setup_Again")}</label>
    <input type="password" id="setup-confirm" class="setup-field" autocomplete="new-password"
      spellcheck="false" placeholder="${wordHtml("Setup_AgainHint")}" value="${esc(U.confirmation)}"
      data-action-input="setup-confirm" aria-describedby="setup-match">
    <div id="setup-match" role="status"></div>
    <div class="dlg-actions">
      <button type="button" class="btn" data-action="setup-back">${wordHtml("Setup_Back")}</button>
      <button type="button" class="btn danger" data-action="setup-finish"
        ${setupBuildReady() ? "" : "disabled"}>
        ${U.busy ? wordHtml("Setup_Setting") : wordHtml("Setup_Finish")}</button>
    </div>`;
}

// The meter, and what was found of the passphrase beneath it. The step is
// drawn with neither and the in-place patch below fills both, so the two
// cannot drift.
function setupMeterMarkup() {
  const meter = U?.strength;
  return meter
    ? `<div class="meter meter-${esc(meter.band)}"><i data-meter-width="${Math.max(4, meter.score)}"></i></div>`
    : "";
}

// The band the meter's colour shows, in words: the colour alone would leave
// a person who cannot tell it apart, or who hears the console, with only the
// bar's length (ADR-0036 Amendment 54).
const STRENGTH_BANDS = {
  too_short: word("Setup_BandTooShort"), weak: word("Setup_BandWeak"), fair: word("Setup_BandFair"), strong: word("Setup_BandStrong"),
};

function setupFindingsMarkup() {
  const meter = U?.strength;
  const band = esc(STRENGTH_BANDS[meter?.band] ?? meter?.band);
  return meter
    ? `<p class="setup-band">${meter.acceptable ? wordHtml("Setup_StrengthAccepted", band) : wordHtml("Setup_StrengthRefused", band)}</p>`
      + `<ul class="setup-findings">${meter.findings.map(line => `<li>${esc(line)}</li>`).join("")}</ul>`
    : "";
}

function setupMismatched() {
  return !!U && U.confirmation.length > 0 && U.confirmation !== U.passphrase;
}

function setupMatchMarkup() {
  return setupMismatched() ? `<p class="setup-danger">${wordHtml("Setup_Mismatch")}</p>` : "";
}

// The one gate for "Set the passphrase": the server's strength verdict,
// AND a non-empty confirmation that matches, AND not mid-request.
function setupBuildReady() {
  return !!U && !U.busy
    && U.strength?.acceptable === true
    && U.confirmation.length > 0
    && U.confirmation === U.passphrase;
}

// Applies a strength answer WITHOUT re-rendering the step. The answer lands
// while the operator is typing, and a re-render replaces the very field
// they are typing in: focus is re-applied to a fresh element with the caret
// wherever the browser puts it, so the cursor jumps on every debounced
// answer and in-flight keystrokes can die. Only the meter, the match hint
// and the build button change, so only they are touched; if any is gone the
// operator has moved on and there is nothing to show.
function setupApplyStrength() {
  const meter = document.getElementById("setup-meter");
  if (meter) {
    meter.innerHTML = setupMeterMarkup();
    // The bar's width cannot be an inline style attribute: the CSP
    // (default-src 'self', no unsafe-inline) blocks those, and the bar, a
    // block with no width of its own, then fills the meter at any score. A
    // CSSOM assignment is permitted.
    const bar = meter.querySelector("[data-meter-width]");
    if (bar) bar.style.width = `${bar.dataset.meterWidth}%`;
  }
  // What was found and whether the two match are said as they change, and
  // only then: each keystroke patches both (ADR-0036 Amendment 17).
  const found = document.getElementById("setup-found");
  if (found) say(found, setupFindingsMarkup());
  const match = document.getElementById("setup-match");
  if (match) say(match, setupMatchMarkup());
  markRefused(document.getElementById("setup-confirm"), setupMismatched());
  const go = document.querySelector('[data-action="setup-finish"]');
  if (go) go.disabled = !setupBuildReady();
}

// SHA-256 as lowercase hex, for comparing secrets without holding them:
// the account step must refuse a password equal to the passphrase, and a
// hash lets it ask that question after the passphrase itself is gone.
// crypto.subtle is available because 127.0.0.1 is a secure context.
async function sha256Hex(text) {
  const digest = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(text));
  return [...new Uint8Array(digest)].map(b => b.toString(16).padStart(2, "0")).join("");
}

function setupStep3() {
  // The first account, inside the ceremony (FR-USR-001): the service is in
  // its bootstrap window — no accounts yet, so create_user needs no session
  // — and this first account becomes the owner (FR-USR-004). The password
  // policy is the server's; the checklist below only repeats its verdict.
  const a = U.account;
  return `
    <h1>${wordHtml("Setup_AccountTitle")}</h1>
    <p>${wordHtml("Setup_AccountWhy")}</p>
    <label class="setup-label">${wordHtml("SignIn_AccountName")}
      <input type="text" id="setup-user" class="setup-field" autocomplete="username"
        spellcheck="false" maxlength="64" value="${esc(a.user)}" data-action-input="setup-user"></label>
    <label class="setup-label">${wordHtml("Setup_AccountPassword")}
      <input type="password" id="setup-user-pass" class="setup-field" autocomplete="new-password"
        spellcheck="false" value="${esc(a.password)}" data-action-input="setup-user-pass"
        aria-describedby="setup-account-rules"></label>
    <label class="setup-label">${wordHtml("Setup_ConfirmPassword")}
      <input type="password" id="setup-user-confirm" class="setup-field" autocomplete="new-password"
        spellcheck="false" value="${esc(a.confirm)}" data-action-input="setup-user-confirm"
        aria-describedby="setup-account-rules"></label>
    <div id="setup-account-rules" role="status"></div>
    <div class="dlg-actions">
      <button type="button" class="btn danger" data-action="setup-create-user"></button>
    </div>`;
}

// The one gate for "Create User": a name, the server's password verdict, a
// password that is not the passphrase (by hash), a matching confirmation,
// and not mid-request.
function setupAccountReady() {
  const a = U?.account;
  return !!a && !U.busy
    && a.user.trim().length > 0
    && a.check?.acceptable === true
    && a.hash !== null && a.hash !== U.passHash
    && a.confirm.length > 0 && a.confirm === a.password;
}

function setupAccountMismatched() {
  const a = U?.account;
  return !!a && a.confirm.length > 0 && a.confirm !== a.password;
}

function setupAccountRulesMarkup() {
  const a = U?.account;
  if (!a) return "";
  const rules = [...(a.check?.findings ?? []).map(line => `<li>${esc(line)}</li>`)];
  if (a.hash !== null && U.passHash && a.hash === U.passHash) {
    rules.push(`<li>${wordHtml("Setup_NotThePassphrase")}</li>`);
  }
  if (setupAccountMismatched()) {
    rules.push(`<li>${wordHtml("Setup_PasswordsMismatch")}</li>`);
  }
  return rules.length ? `<ul class="setup-findings">${rules.join("")}</ul>` : "";
}

// Same in-place discipline as the strength meter: the checklist and the
// button change while the operator types, so only they are touched, and the
// checklist is said only when it changes (ADR-0036 Amendment 17). The step is
// drawn with the button bare, and this, which ends every drawing of it, gives
// the button its state and its words.
function setupApplyAccount() {
  const host = document.getElementById("setup-account-rules");
  if (host) say(host, setupAccountRulesMarkup());
  markRefused(document.getElementById("setup-user-confirm"), setupAccountMismatched());
  const go = document.querySelector('[data-action="setup-create-user"]');
  if (go) {
    go.disabled = !setupAccountReady();
    go.textContent = U.busy ? word("Setup_Creating") : word("Setup_Create");
  }
}

// Debounced like the strength meter, and for the same reason: the policy is
// the server's, asked per pause rather than per keystroke. The hash rides
// the same beat so the not-the-passphrase verdict stays current.
let setupPasswordTimer = null;
function setupSchedulePasswordCheck() {
  clearTimeout(setupPasswordTimer);
  setupPasswordTimer = setTimeout(async () => {
    const account = U?.account;
    if (!account) return;
    const candidate = account.password;
    if (!candidate) {
      account.check = null;
      account.hash = null;
      setupApplyAccount();
      return;
    }

    try {
      const [response, hash] = await Promise.all([
        fetch("/api/password-check", {
          method: "POST",
          headers: { "Content-Type": "application/json", "Authorization": "Bearer " + token },
          body: JSON.stringify({ candidate }),
        }),
        sha256Hex(candidate),
      ]);
      if (U?.account !== account || account.password !== candidate) return;
      account.hash = hash;
      if (response.ok) account.check = await response.json();
      // Patched in place, never a full step re-render — the same rule the
      // strength meter follows, pinned by SetupWizardScriptTests.
      setupApplyAccount();
    } catch {
      // The checklist is a courtesy; create_user is where the policy is enforced.
    }
  }, 250);
}

// Debounced so a fast typist does not queue a request per keystroke. The
// scoring is the server's so there is exactly one implementation of the
// policy — see WebConsoleHost.AssessPassphraseAsync for why that is worth a
// round trip.
let setupStrengthTimer = null;
let setupStrengthWarned = false;
function setupScheduleStrength() {
  clearTimeout(setupStrengthTimer);
  setupStrengthTimer = setTimeout(async () => {
    const candidate = U?.passphrase ?? "";
    if (!candidate) { if (U) { U.strength = null; setupApplyStrength(); } return; }
    try {
      const response = await fetch("/api/passphrase-strength", {
        method: "POST",
        headers: { "Content-Type": "application/json", "Authorization": "Bearer " + token },
        body: JSON.stringify({ candidate }),
      });
      if (!response.ok || !U) {
        trace("setupScheduleStrength", `no meter update — status ${response.status}, ceremony ${U ? "live" : "gone"}`);
        return;
      }
      U.strength = await response.json();
      // Patched in place, never a full step re-render: the answer arrives
      // while the operator is typing, and rebuilding the step would replace
      // the focused field — SetupWizardScriptTests pins this.
      setupApplyStrength();
    } catch {
      // The meter is a courtesy; the submit is where the policy is enforced.
      // But a meter that never answers leaves step 2's Continue disabled with
      // nothing on screen saying why — so this failure gets a voice, once.
      trace("setupScheduleStrength", "strength probe failed — Continue stays disabled until it answers");
      if (!setupStrengthWarned) {
        setupStrengthWarned = true;
        toast("warn", word("Setup_MeterUnreached", word("Setup_Finish")), { words: true });
      }
    }
  }, 250);
}

const setupActions = {
  "setup-ack"(el) { U.acknowledged = el.checked; setupRender(); },

  "setup-begin"() { if (U.acknowledged) { U.step = 2; setupRender(); } },

  "setup-back"() { U.step = Math.max(1, U.step - 1); setupRender(); },

  "setup-pass"(el) {
    U.passphrase = el.value;
    // No re-render here: it would replace the field the person is typing in.
    setupScheduleStrength();
    setupApplyStrength();
  },

  "setup-confirm"(el) {
    U.confirmation = el.value;
    setupApplyStrength();
  },

  async "setup-finish"() {
    trace("setup-finish", "posting /api/setup");
    U.busy = true;
    setupRender();
    let body;
    try {
      const response = await fetch("/api/setup", {
        method: "POST",
        headers: { "Content-Type": "application/json", "Authorization": "Bearer " + token },
        body: JSON.stringify({
          passphrase: U.passphrase, confirmation: U.confirmation, acknowledged: U.acknowledged,
        }),
      });
      body = await response.json();
    } catch {
      trace("setup-finish", "fetch failed — console unreachable");
      U.busy = false;
      toast("bad", word("Api_NotAnswering"), { words: true });
      setupRender();
      return;
    }

    trace("setup-finish", { outcome: body?.outcome ?? null });
    U.busy = false;
    if (body?.outcome !== "provisioned") {
      if (body?.detail) toast("warn", body.detail);
      else toast("warn", word("Setup_DidNotComplete"), { words: true });
      if (body?.outcome === "weak") { U.step = 2; U.strength = null; setupScheduleStrength(); }
      setupRender();
      return;
    }

    // The hash first, the wipe second: the account step must refuse a
    // password equal to the passphrase, and once the secret is cleared a
    // hash is the only form of it this page may keep (pinned by
    // SetupWizardScriptTests).
    U.passHash = await sha256Hex(U.passphrase);
    U.passphrase = "";
    U.confirmation = "";
    U.strength = null;
    U.setupLines = body.lines ?? [];

    // The passphrase is the whole ceremony's credential (ADR-0060): nothing
    // else is produced or saved. Whether the ceremony is over depends on
    // whether the installation has its first account. The account step is
    // claimed BEFORE the refresh so renderSetupGate keeps this gate up while
    // the service re-describes itself.
    U.step = 3;
    await refreshDesc();
    if (S.setupState === "users_required") {
      // No report here: nothing may sit over the ceremony (setupRender).
      // Step 3 opens by saying the installation is set up, and the
      // service's lines wait in U.setupLines for the "Setup complete"
      // report the ceremony ends with.
      setupRender();
      return;
    }

    const lines = U.setupLines;
    U = null;
    S.setupRequired = false;
    renderSetupGate();
    renderSignIn();
    reportDialog(word("Setup_Complete"), lines);
    refreshAll();
  },

  "setup-user"(el) {
    U.account.user = el.value;
    setupApplyAccount();
  },

  "setup-user-pass"(el) {
    U.account.password = el.value;
    // No re-render here either: the checklist answer patches in place.
    setupSchedulePasswordCheck();
    setupApplyAccount();
  },

  "setup-user-confirm"(el) {
    U.account.confirm = el.value;
    setupApplyAccount();
  },

  async "setup-create-user"() {
    // The bootstrap window (ADR-0045 §5): no accounts exist, so create_user
    // needs no session — and the account it creates is the owner. Then sign
    // straight in as them, because a wizard that ends at a login form asking
    // for what was just typed is a wizard with one step too many.
    const account = U.account;
    U.busy = true;
    setupApplyAccount();

    let created;
    try {
      created = await api({
        command: "create_user", name: account.user.trim(), password: account.password,
      });
    } catch (error) {
      U.busy = false;
      toast("bad", error?.message, { words: error?.words });
      setupApplyAccount();
      return;
    }

    if (created?.result === "error") {
      U.busy = false;
      if (created.message) toast("warn", created.message);
      else toast("warn", word("Setup_NotCreated"), { words: true });
      setupApplyAccount();
      return;
    }

    let answered = null;
    try {
      answered = await api({ command: "login", user: account.user.trim(), password: account.password });
    } catch {
      // Signing in is a convenience on top of a created account; the gate
      // below handles a service that would not answer.
    }

    trace("setup-done", { result: answered?.result ?? null });
    U.busy = false;
    const lines = U.setupLines;
    U = null;

    if (answered?.result === "session") {
      rememberSession(answered.token);
      S.signedInUser = answered.user;
      S.signInRequired = false;
      S.everRefused = false;
    }

    S.setupRequired = false;
    renderSetupGate();
    renderSignIn();
    connectEvents();
    reportDialog(word("Setup_Complete"), lines);
    refreshAll();
    refreshDesc();
  },
};

const actions = {
  "toast-dismiss"(el) { letToastGo(el.closest(".toast")); },

  // Letting go asks for everything again at once, rather than leaving the
  // figures as they were until each poll next comes round.
  "hold-updates"(el) {
    S.updatesHeld = !S.updatesHeld;
    el.setAttribute("aria-pressed", String(S.updatesHeld));
    renderConn();
    if (!S.updatesHeld) refreshAll();
  },

  // The link past the bar names the page's main region, and an address
  // naming no view shows the overview, so it is followed here and not by
  // the browser: focus goes to the heading of the view on show.
  "skip-to-view"(el, event) {
    event.preventDefault();
    document.querySelector(`#view-${S.view} > h2`)?.focus();
  },

  async "set-log-level"(el) {
    await withBusy(el, async () => {
      const category = document.getElementById("diag-category").value.trim();
      const result = await run(
        { command: "set_log_level", category: category || null, level: document.getElementById("diag-level").value },
        { errToast: word("DiagAct_LevelRefused") });
      if (result?.result === "configuration_change") {
        toast("ok", result.lines[0]);
        refreshDiagnostics();
      }
    });
  },

  async "export-diagnostics"(el) {
    await withBusy(el, async () => {
      const result = await run(
        { command: "export_diagnostics", includePaths: S.bundlePaths },
        { errToast: word("DiagAct_BundleRefused") });
      if (result?.result !== "diagnostic_bundle") return;

      // The service sends the bytes and writes no file (T-16): the browser
      // saves them where its person chooses, under the name the service
      // suggested, which names the moment and not the machine.
      const bytes = Uint8Array.from(atob(result.contentBase64), c => c.charCodeAt(0));
      const url = URL.createObjectURL(new Blob([bytes], { type: "application/zip" }));
      const link = document.createElement("a");
      link.href = url;
      link.download = result.fileName;
      document.body.appendChild(link);
      link.click();
      link.remove();
      setTimeout(() => URL.revokeObjectURL(url), 1000);

      const records = counted(result.logRecords, "DiagAct_Records", fmtCount(result.logRecords));
      const older = counted(result.logRecordsLeftOut, "DiagAct_LeftOut", fmtCount(result.logRecordsLeftOut));
      const saved = result.logRecordsLeftOut > 0
        ? result.includesPaths ? word("DiagAct_SavedOlderPaths", records, older) : word("DiagAct_SavedOlder", records, older)
        : result.includesPaths ? word("DiagAct_SavedPaths", records) : word("DiagAct_Saved", records);
      toast("ok", saved, { words: true });
    });
  },

  async "clear-log"() {
    // Clears this page, never the service's ring: two consoles may be watching
    // and neither owns the history.
    S.logRecords = [];
    S.logDropped = false;
    renderDiagnostics();
  },

  async "backup"(el) {
    await withBusy(el, async () => {
      const result = await run(
        { command: "run_backup", setName: el.dataset.set, full: false },
        { errToast: word("Backup_Refused") });
      if (result?.result === "job_accepted") {
        toast("ok", word("Backup_Queued", el.dataset.set, result.jobId), { words: true });
        refreshJobs();
        location.hash = "#jobs";
      }
    });
  },

  async "sync"(el) {
    await withBusy(el, async () => {
      const result = await run(
        { command: "sync", backupSetName: el.dataset.set ?? null, destinationName: null },
        { errToast: word("MaintAct_SyncRefused") });
      if (result?.result === "sync") {
        reportDialog(word("MaintAct_Sync"), linesSaid(result), word("MaintAct_SyncLead"));
      }
      refreshStatus();
    });
  },

  async "sync-explicit"(el) {
    const set = document.getElementById("sync-set").value || null;
    const dest = document.getElementById("sync-dest").value || null;
    await withBusy(el, async () => {
      const result = await run(
        { command: "sync", backupSetName: set, destinationName: dest },
        { errToast: word("MaintAct_SyncRefused") });
      if (result?.result === "sync") {
        reportDialog(word("MaintAct_Sync"), linesSaid(result), word("MaintAct_SyncLead"));
      }
      refreshStatus();
    });
  },

  async "cancel-job"(el) {
    await withBusy(el, async () => {
      trace("cancel-job", { jobId: el.dataset.job });
      const result = await run(
        { command: "cancel_job", jobId: el.dataset.job }, { errToast: word("JobCancel_Refused") });
      trace("cancel-job", { jobId: el.dataset.job, acknowledged: !!result });
      if (result) {
        // The card carries the state from here: the button disarms and the
        // badge says Cancelling… until the journal settles the job — a
        // toast alone was missable, and a still-identical card after a
        // successful command read as a click that did nothing.
        CANCELLING.add(el.dataset.job);
        toast("ok", word("JobCancel_Commanded", word("JobState_Cancelled")), { words: true });
      }
      await refreshJobs();
    });
  },

  async "verify"(el) {
    const level = document.getElementById("verify-level").value;
    await withBusy(el, async () => {
      const result = await run({ command: "verify", level }, { errToast: word("MaintAct_VerifyRefused") });
      if (result?.result === "verification") {
        const clean = Number(result.failures) === 0;
        // Sealed records on a write-only set are a stated incapacity, not
        // damage and not a clean content check (ADR-0042).
        const sealed = Number(result.sealedRecords ?? 0);
        const verified = word("MaintAct_Verified",
          counted(result.objectsChecked, "MaintAct_Blobs", fmtCount(result.objectsChecked)), result.level,
          counted(result.failures, "MaintAct_Failures", fmtCount(result.failures)));
        toast(clean ? "ok" : "bad",
          sealed ? word("MaintAct_VerifiedThen", verified, counted(sealed, "MaintAct_Sealed", fmtCount(sealed))) : verified,
          { words: true });
      }
    });
  },

  async "check"(el) {
    const level = document.getElementById("verify-level").value;
    await withBusy(el, async () => {
      const result = await run({ command: "check", level }, { errToast: word("MaintAct_CheckRefused") });
      if (result?.result === "check") {
        if (result.findings.length === 0) toast("ok", word("MaintAct_CheckClean"), { words: true });
        else reportDialog(word("MaintAct_Findings"), result.findings);
      }
    });
  },

  async "verify-destination"(el) {
    const set = document.getElementById("vd-set").value || null;
    const dest = document.getElementById("vd-dest").value || null;
    const depth = document.querySelector("input[name=vd-depth]:checked").value;
    await withBusy(el, async () => {
      const result = await run(
        { command: "verify_destination", backupSetName: set, destinationName: dest, full: depth === "full", probe: depth === "probe" },
        { errToast: word("MaintAct_DestinationRefused") });
      if (result?.result === "verify_destination") {
        reportDialog(
          Number(result.damaged) === 0
            ? word("MaintAct_DestinationClean")
            : counted(result.damaged, "MaintAct_DestinationDamaged", fmtCount(result.damaged)),
          result.lines);
      }
    });
  },

  // A destination's drill, now (FR-DRL-003, contract 1.58). The service
  // records it where the schedule records it and raises or clears the drill
  // notice, so the page shows its answer and reads the row again.
  async "drill"(el) {
    await withBusy(el, async () => {
      const result = await run(
        { command: "run_drill", backupSetName: el.dataset.set, destinationName: el.dataset.destination },
        { errToast: word("DrillRun_Refused") });
      if (result?.result === "drill") {
        reportDialog(
          Number(result.failed) > 0 ? word("DrillRun_TitleFailed") : word("DrillRun_Title"),
          result.lines,
          word("DrillRun_Lead"));
      }
      refreshStatus();
    });
  },

  async "retention-dry"(el) {
    await withBusy(el, async () => {
      const result = await run(
        { command: "retention", apply: false },
        { errToast: word("MaintAct_RetentionRefused") });
      if (result?.result === "retention") {
        reportDialog(word("MaintAct_DryRun"), linesSaid(result), word("MaintAct_DryRunLead"));
      }
    });
  },

  // The service holds the key that publishes and not the key that
  // authorises a deletion (ADR-0055), so applying asks for the passphrase.
  // It goes to this console's own endpoint, which derives each set's grant
  // and sends the service only the sealed envelopes.
  "retention-apply"() {
    openDialog(`
      <div id="retention-confirm"${inWords()}>
      <h3>${esc(word("RetApply_Title"))}</h3>
      <p class="dlg-sub">${esc(word("RetApply_Lead"))}</p>
      <p class="dlg-sub">${esc(word("RetApply_Authority"))}</p>
      <label class="field" for="retention-passphrase">${esc(word("Confirming_Passphrase"))}</label>
      <input type="password" id="retention-passphrase" autocomplete="current-password" data-arms="confirm-word"
        aria-describedby="retention-said">
      <div id="retention-said" role="alert"></div>
      <label class="field" for="confirm-word">${wordHtml("Confirming_Type", "<b>apply</b>")}</label>
      <input type="text" id="confirm-word" class="confirm-word" autocomplete="off" spellcheck="false"
             data-action-input="confirm-word" data-word="apply" data-enables="retention-apply-go"
             data-needs="retention-passphrase">
      <div class="dlg-actions">
        <button type="button" class="btn" data-action="close-dialog">${esc(word("Confirming_Cancel"))}</button>
        <button type="button" class="btn danger" id="retention-apply-go" data-action="retention-apply-go" disabled>${esc(word("RetApply_Go"))}</button>
      </div>
      </div>`);
    document.getElementById("retention-passphrase").focus();
  },

  async "retention-apply-go"(el) {
    const passphrase = document.getElementById("retention-passphrase")?.value ?? "";
    if (!passphrase) { toast("warn", word("Confirming_EnterPassphrase"), { words: true }); return; }
    await withBusy(el, async () => {
      let response;
      try {
        response = await fetch("/api/retention-apply", {
          method: "POST",
          headers: session
            ? { "Content-Type": "application/json", "Authorization": "Bearer " + token, "X-FallbackPlan-Session": session }
            : { "Content-Type": "application/json", "Authorization": "Bearer " + token },
          body: JSON.stringify({ passphrase }),
        });
      } catch {
        toast("warn", word("Confirming_NotAnswering"), { words: true });
        return;
      }
      const body = await safeJson(response);
      if (!response.ok) {
        if (body?.message) toast("bad", body.message);
        else toast("bad", word("RetApply_Refused"), { words: true });
        return;
      }
      if (body?.outcome === "applied") {
        reportDialog(word("RetApply_Applied"), linesSaid(body));
        refreshStatus(); refreshSnapshots();
        return;
      }
      // Said beside the field it is about, so a mistyped passphrase can be
      // typed again without opening the dialog afresh. The slot is an alert
      // region from the dialog's opening: a screen reader announces a change
      // inside a region it already knows, and commonly not one that arrives
      // with its message (WCAG 4.1.3, ADR-0036 Amendment 16).
      // A passphrase that opens nothing is answered with the one that would
      // (WCAG 3.3.3, ADR-0036 Amendment 52).
      const wrong = body?.outcome === "wrong";
      const said = document.getElementById("retention-said");
      const why = body?.detail ?? word("RetApply_Refused");
      if (said) {
        said.innerHTML = `<ul class="warnings"><li>${esc(wrong
          ? word("Confirming_Suggested", why, word("RetApply_WhichPassphrase")) : why)}</li></ul>`;
      }
      markRefused(document.getElementById("retention-passphrase"), wrong);
    });
  },

  // A person deletes one snapshot (FR-GC-013, ADR-0080). The dialog opens on
  // the dry run, which needs no passphrase and says which copies hold the
  // snapshot, or why it cannot go; only then does it ask for the word and
  // the passphrase. The passphrase goes to this console's own endpoint, which
  // derives the set's grant and sends the service only the sealed envelope.
  async "delete-snapshot"(el) {
    const snapshotId = el.dataset.snapshot;
    const setId = el.dataset.set;
    const snapshot = S.snapshots.find(s => s.snapshotId === snapshotId);
    const named = `<b>${esc(setName(setId))}</b>`;
    const which = snapshot ? wordHtml("SnapDelete_Which", esc(fmtWhen(snapshot.capturedAt)), named) : named;
    const asking = `delete-asking-${++deletionDialogs}`;
    openDialog(`
      <div id="snapshot-delete"${inWords()}>
      <h3>${esc(word("SnapDelete_Title"))}</h3>
      <p class="dlg-sub" id="${asking}">${wordHtml("SnapDelete_Asking", which)}</p>
      <div class="dlg-actions"><button type="button" class="btn" data-action="close-dialog">${esc(word("Confirming_Cancel"))}</button></div>
      </div>`);

    let preview = null;
    let refusal = null;
    try {
      const result = await api({ command: "delete_snapshots", setId, snapshotIds: [snapshotId], apply: false });
      if (result.result === "snapshots_deleted") preview = result;
      else refusal = result.message ?? word("SnapDelete_Unexpected");
    } catch (error) {
      refusal = error.message;
    }

    // The answer belongs to this dialog only while it is still the one open:
    // not after Cancel, and not over a dialog opened since for something else.
    if (!document.getElementById(asking)) return;
    if (refusal !== null) {
      openDialog(`
        <div id="snapshot-delete"${inWords()}>
        <h3>${esc(word("SnapDelete_Title"))}</h3>
        <p class="dlg-sub">${wordHtml("SnapDelete_CannotGo", which)}</p>
        <ul class="warnings"><li>${esc(refusal)}</li></ul>
        <div class="dlg-actions"><button type="button" class="btn primary" data-action="close-dialog">${esc(word("Report_Close"))}</button></div>
        </div>`);
      return;
    }

    openDialog(`
      <div id="snapshot-delete"${inWords()}>
      <h3>${esc(word("SnapDelete_Title"))}</h3>
      <p class="dlg-sub">${wordHtml("SnapDelete_Lead", which)}</p>
      <pre class="report">${linesSaid(preview).map(line => line.html).join("\n") || esc(word("Report_Nothing"))}</pre>
      <p class="dlg-sub">${esc(word("SnapDelete_Authority"))}</p>
      <label class="field" for="delete-passphrase">${esc(word("Confirming_Passphrase"))}</label>
      <input type="password" id="delete-passphrase" autocomplete="current-password" data-arms="confirm-word"
        aria-describedby="delete-said">
      <div id="delete-said" role="alert"></div>
      <label class="field" for="confirm-word">${wordHtml("Confirming_Type", "<b>delete</b>")}</label>
      <input type="text" id="confirm-word" class="confirm-word" autocomplete="off" spellcheck="false"
             data-action-input="confirm-word" data-word="delete" data-enables="delete-snapshot-go"
             data-needs="delete-passphrase">
      <div class="dlg-actions">
        <button type="button" class="btn" data-action="close-dialog">${esc(word("Confirming_Cancel"))}</button>
        <button type="button" class="btn danger" id="delete-snapshot-go" data-action="delete-snapshot-go"
                data-snapshot="${esc(snapshotId)}" data-set="${esc(setId)}" disabled>${esc(word("SnapDelete_Go"))}</button>
      </div>
      </div>`);
    document.getElementById("delete-passphrase").focus();
  },

  async "delete-snapshot-go"(el) {
    const passphrase = document.getElementById("delete-passphrase")?.value ?? "";
    if (!passphrase) { toast("warn", word("Confirming_EnterPassphrase"), { words: true }); return; }
    await withBusy(el, async () => {
      let response;
      try {
        response = await fetch("/api/delete-snapshots", {
          method: "POST",
          headers: session
            ? { "Content-Type": "application/json", "Authorization": "Bearer " + token, "X-FallbackPlan-Session": session }
            : { "Content-Type": "application/json", "Authorization": "Bearer " + token },
          body: JSON.stringify({ setId: el.dataset.set, snapshotIds: [el.dataset.snapshot], passphrase }),
        });
      } catch {
        toast("warn", word("Confirming_NotAnswering"), { words: true });
        return;
      }
      const body = await safeJson(response);
      if (!response.ok) {
        if (body?.message) toast("bad", body.message);
        else toast("bad", word("SnapDelete_Refused"), { words: true });
        return;
      }
      if (body?.outcome === "applied") {
        const outcome = body.snapshots?.[0];
        const awaiting = outcome?.awaiting ?? [];
        if (outcome?.state === "deleted") {
          reportDialog(word("SnapDelete_Deleted"), linesSaid(body), word("SnapDelete_DeletedLead"));
        } else {
          reportDialog(word("SnapDelete_Pending"), linesSaid(body), awaiting.length
            ? word("SnapDelete_PendingOn", fmtList(awaiting))
            : word("SnapDelete_PendingAgain"));
        }
        refreshStatus(); refreshSnapshots();
        return;
      }
      // Beside the field it is about, and heard, as retention's is.
      const wrong = body?.outcome === "wrong";
      const named = setById(el.dataset.set)?.name;
      const said = document.getElementById("delete-said");
      const why = body?.detail ?? word("SnapDelete_Refused");
      if (said) {
        said.innerHTML = `<ul class="warnings"><li>${esc(wrong
          ? word("Confirming_Suggested", why,
            named ? word("SnapDelete_WhichPassphrase", named) : word("SnapDelete_WhichPassphraseUnnamed"))
          : why)}</li></ul>`;
      }
      markRefused(document.getElementById("delete-passphrase"), wrong);
    });
  },

  async "show-config"() {
    const result = await run(
      { command: "export_configuration" },
      { errToast: word("MaintAct_ExportRefused") });
    if (result?.result === "configuration") {
      let pretty = result.json;
      try { pretty = JSON.stringify(JSON.parse(result.json), null, 2); } catch { /* shown raw */ }
      reportDialog(word("MaintAct_Configuration"), [pretty], word("MaintAct_ConfigurationLead"));
    }
  },

  async "browse"(el) {
    const source = await unlockSource(() => setById(el.dataset.setId), word("Gate_ForBrowsing"));
    if (!source) return;
    B = { source, snapshot: el.dataset.snapshot };
    await openBrowser(el.dataset.snapshot, "");
  },

  async "browse-to"(el) { await openBrowser(el.dataset.snapshot, el.dataset.path); },

  "restore"(el) {
    // The wizard unlocks its own source: the browser's closes, and the
    // passphrase is asked for again (FR-WOR-007).
    if (B) { run({ command: "close_restore_source", sourceId: B.source }); B = null; }
    openRestoreWizard({ snapshotId: el.dataset.snapshot, path: el.dataset.path ?? "" });
  },

  // Asked of the service afresh: a notice outlives the run it names until it
  // is resolved, and the run may have finished elsewhere meanwhile.
  async "resume-run"(el) {
    await withBusy(el, async () => {
      const listed = await run({ command: "list_restore_runs" }, { errToast: word("Resume_NoRuns") });
      if (listed?.result !== "restore_runs") return;
      S.restoreRuns = listed.runs;
      const named = listed.runs.find(candidate => candidate.run === el.dataset.run);
      if (!named) {
        toast("warn", word("Resume_Gone"), { words: true });
        if (S.view === "snapshots") renderSnapshots();
        return;
      }
      if (B) { run({ command: "close_restore_source", sourceId: B.source }); B = null; }
      openRestoreWizard({ resume: named });
    });
  },

  "forget-run"(el) {
    const named = S.restoreRuns.find(candidate => candidate.run === el.dataset.run);
    openDialog(`
      <div id="forget-run-confirm"${inWords()}>
      <h3>${esc(word("ForgetRun_Title"))}</h3>
      <p class="dlg-sub">${named ? wordHtml("ForgetRun_Which", describeRun(named))
        : wordHtml("ForgetRun_Unlisted", `<span class="mono">${esc(el.dataset.run)}</span>`)}</p>
      <p class="dlg-sub">${esc(word("ForgetRun_Lead"))}</p>
      <div class="dlg-actions">
        <button type="button" class="btn" data-action="close-dialog">${esc(word("LetGo_Cancel"))}</button>
        <button type="button" class="btn primary" id="forget-run-go" data-action="forget-run-go" data-run="${esc(el.dataset.run)}">${esc(word("LetGo_One"))}</button>
      </div>
      </div>`);
  },

  "forget-receipt"(el) {
    openDialog(`
      <div id="forget-receipt-confirm"${inWords()}>
      <h3>${esc(word("ForgetReceipt_Title"))}</h3>
      <p class="dlg-sub">${wordHtml("ForgetReceipt_Which", `<span class="mono">${esc(el.dataset.run)}</span>`)}</p>
      <p class="dlg-sub">${esc(word("ForgetReceipt_Lead"))}</p>
      <div class="dlg-actions">
        <button type="button" class="btn" data-action="close-dialog">${esc(word("LetGo_Cancel"))}</button>
        <button type="button" class="btn primary" id="forget-receipt-go" data-action="forget-receipt-go" data-run="${esc(el.dataset.run)}">${esc(word("LetGo_One"))}</button>
      </div>
      </div>`);
  },

  async "forget-receipt-go"(el) {
    await withBusy(el, async () => {
      const result = await run(
        { command: "forget_restore_receipt", run: el.dataset.run },
        { okToast: word("LetGo_Done"), errToast: word("LetGo_Refused") });
      if (result) {
        closeDialog();
        refreshRestoreReceipts();
      }
    });
  },

  async "forget-run-go"(el) {
    await withBusy(el, async () => {
      const result = await run(
        { command: "forget_restore_run", run: el.dataset.run },
        { okToast: word("LetGo_Done"), errToast: word("LetGo_Refused") });
      if (result) {
        closeDialog();
        refreshSnapshots();
        refreshStatus();
      }
    });
  },

  "forget-all-runs"() {
    openDialog(`
      <div id="forget-all-runs-confirm"${inWords()}>
      <h3>${esc(word("ForgetAllRuns_Title"))}</h3>
      <p class="dlg-sub">${esc(counted(S.restoreRuns.length, "ForgetAllRuns_Count", fmtCount(S.restoreRuns.length)))}</p>
      <p class="dlg-sub">${esc(word("ForgetAllRuns_Lead"))}</p>${pickList(
        S.restoreRuns.map(named => ({ name: named.run, label: named.set
          ? word("ForgetAllRuns_Label", named.set, rel(named.beganAt)) : word("ForgetAllRuns_LabelNoSet", rel(named.beganAt)) })),
        word("ForgetAllRuns_Picks"))}${daysField("forget-all-runs-days", word("ForgetAllRuns_Days"))}
      <div class="dlg-actions">
        <button type="button" class="btn" data-action="close-dialog">${esc(word("LetGo_Cancel"))}</button>
        <button type="button" class="btn primary" id="forget-all-runs-go" data-action="forget-all-runs-go">${esc(word("LetGo_All"))}</button>
      </div>
      </div>`);
  },

  // Asked again as the person confirms, so a run that finished since the
  // card was drawn is not asked after, and one left unfinished since is.
  async "forget-all-runs-go"(el) {
    const age = olderThanDays("forget-all-runs-days");
    if (age.refused) { toast("warn", word("LetGo_DaysRefused"), { words: true }); return; }
    const keep = untickedPicks();
    await withBusy(el, async () => {
      const listed = await run({ command: "list_restore_runs" }, { errToast: word("LetGo_Refused") });
      if (!listed) return;
      const kept = listed.runs.filter(named => keep.has(named.run)).length;
      const asked = listed.runs.filter(named =>
        !keep.has(named.run) && (age.days === null || Number(named.beganAt) < age.cutoff));
      const younger = listed.runs.length - asked.length - kept;
      await letEachGo(asked.map(named => named.run), named => ({ command: "forget_restore_run", run: named }), {
        note: staysNote(younger ? counted(younger, "ForgetAllRuns_Younger", fmtCount(younger), age.within) : "", kept),
        named: [],
      });
      refreshSnapshots();
      refreshStatus();
    });
  },

  "forget-all-receipts"() {
    openDialog(`
      <div id="forget-all-receipts-confirm"${inWords()}>
      <h3>${esc(word("ForgetAllReceipts_Title"))}</h3>
      <p class="dlg-sub">${esc(counted(S.restoreReceiptsTotal, "ForgetAllReceipts_Count", fmtCount(S.restoreReceiptsTotal)))}</p>
      <p class="dlg-sub">${esc(word("ForgetAllReceipts_Lead"))}</p>${pickList(
        S.restoreReceipts.map(kept => ({ name: kept.run, label: kept.problem ? word("ForgetAllReceipts_Unreadable")
          : kept.set ? word("ForgetAllReceipts_Label", kept.set, rel(kept.endedAt)) : word("ForgetAllReceipts_LabelNoSet", rel(kept.endedAt)) })),
        S.restoreReceiptsTotal > S.restoreReceipts.length
          ? word("ForgetAllReceipts_PicksSome")
          : word("LetGo_PickAll"))}${daysField("forget-all-receipts-days", word("ForgetAllReceipts_Days"))}
      <div class="dlg-actions">
        <button type="button" class="btn" data-action="close-dialog">${esc(word("LetGo_Cancel"))}</button>
        <button type="button" class="btn primary" id="forget-all-receipts-go" data-action="forget-all-receipts-go">${esc(word("LetGo_All"))}</button>
      </div>
      </div>`);
  },

  // Asked with no limit, since the card shows only the newest.
  async "forget-all-receipts-go"(el) {
    const age = olderThanDays("forget-all-receipts-days");
    if (age.refused) { toast("warn", word("LetGo_DaysRefused"), { words: true }); return; }
    const keep = untickedPicks();
    await withBusy(el, async () => {
      const listed = await run({ command: "list_restore_receipts" }, { errToast: word("LetGo_Refused") });
      if (!listed) return;
      const chosen = listed.receipts.filter(kept => !keep.has(kept.run));
      const unticked = listed.receipts.length - chosen.length;
      // A receipt that does not say when its run ended cannot be judged, so
      // it stays and is named, as the command line names it.
      const undated = age.days === null ? [] : chosen.filter(kept => !kept.endedAt);
      const asked = chosen.filter(kept => age.days === null || (kept.endedAt && Number(kept.endedAt) < age.cutoff));
      const younger = chosen.length - asked.length - undated.length;
      await letEachGo(asked.map(kept => kept.run), named => ({ command: "forget_restore_receipt", run: named }), {
        note: staysNote(younger ? counted(younger, "ForgetAllReceipts_Younger", fmtCount(younger), age.within) : "", unticked),
        named: undated.map(kept => ({ name: kept.run, message: word("ForgetAllReceipts_Undated") })),
      });
      refreshRestoreReceipts();
    });
  },

  async "gate-unlock"(el) {
    if (!G) return;
    const passphrase = document.getElementById("gate-passphrase")?.value ?? "";
    if (!passphrase) { toast("warn", word("Gate_EnterPassphrase"), { words: true }); return; }
    await withBusy(el, async () => {
      const answer = await gateGrants(passphrase);
      if (!G) return; // closed while the passphrase was being checked
      const grant = answer.grants?.[G.set.id];
      if (answer.outcome !== "verified" || !grant) {
        if (answer.outcome === "unavailable") {
          const detail = answer.detail
            ?? (answer.unanswered ? word("Gate_NotAnswering") : answer.unsaid ? word("Gate_Refused") : null);
          gateSay(detail ? word("Gate_CannotCheck", detail) : word("Gate_CannotCheckUnsaid"));
        } else {
          gateSay(word("Gate_Wrong"), true);
        }
        return;
      }
      let why = null;
      const opened = await run(
        { command: "open_restore_source", setName: G.set.name, envelope: grant },
        { errToast: word("Gate_WouldNotOpen"), refused: reason => { why = reason; } });
      if (!G) {
        if (opened?.result === "restore_source") run({ command: "close_restore_source", sourceId: opened.sourceId });
        return;
      }
      if (opened?.result !== "restore_source") {
        gateSay(why ? word("Gate_WouldNotOpenBecause", why) : word("Gate_WouldNotOpenUnsaid"));
        return;
      }
      const pending = G;
      G = null;
      pending.resolve(opened.sourceId);
    });
  },

  async "what-changed"(el) {
    const name = el.dataset.set;
    const source = await unlockSource(() => S.sets.find(s => s.name === name) ?? null, word("Gate_ForComparing"));
    if (!source) return;
    try {
      const result = await run(
        { command: "preview_set_changes", setName: name, source },
        { errToast: word("Toast_CouldNotCompare") });
      if (result?.result !== "set_change_preview") { closeDialog(); return; }
      const report = comparisonReport(result);
      reportDialog(word("Changed_Title", name),
        [report.summary, "", ...(report.detail ? report.detail.split("\n") : [])],
        word("Changed_Sub"));
    } finally {
      run({ command: "close_restore_source", sourceId: source });
    }
  },

  async "restore-receipt-files"(el) {
    const { run: name, setId } = el.dataset;
    const source = await unlockSource(() => S.sets.find(s => s.id === setId) ?? null, word("Gate_ForReceipt"));
    if (!source) return;
    try {
      const result = await run(
        { command: "get_restore_receipt", run: name, source, limit: RESTORE_RECEIPT_FILES_SHOWN },
        { errToast: word("NotRestored_Refused") });
      if (result?.result !== "restore_receipt") { closeDialog(); return; }
      // An outcome this page has no word for is said as the service sent it.
      const outcome = item => item.outcome === "failed" ? word("NotRestored_Failed")
        : item.outcome === "skipped" ? word("NotRestored_Skipped")
        : item.outcome === "degraded" ? word("NotRestored_Degraded") : item.outcome;
      // Why is in the language the run said it in (ADR-0238 Amendment 4).
      const why = item => `<span${saidIn(result.receipt.language)}>${esc(item.detail)}</span>`;
      const lines = result.items.map(item => item.detail
        ? { html: wordHtml("NotRestored_LineWhy", esc(outcome(item)), esc(item.path), why(item)) }
        : word("NotRestored_Line", outcome(item), item.path));
      if (result.unlisted) lines.push(counted(result.unlisted, "NotRestored_More", fmtCount(result.unlisted)));
      reportDialog(word("NotRestored_Title", name), lines,
        word("NotRestored_Sub", result.receipt.writtenTo ?? "?"));
    } finally {
      run({ command: "close_restore_source", sourceId: source });
    }
  },

  "job-details"(el) {
    const job = S.jobs.find(j => j.id === el.dataset.job);
    if (!job) return;
    // The summary is a join of the row's own record with its committed
    // snapshot (S.snapshots carries capture facts and the per-destination
    // vocabulary) — no new ask; the details are one click deeper.
    const snapshot = job.snapshotId ? S.snapshots.find(s => s.snapshotId === job.snapshotId) : null;
    const state = JOBSTATE[job.state] ?? { cls: "", label: job.state };
    openDialog(`
      <div id="job-details"${inWords()}>
      <h3>${esc(word("JobDialog_Title", setName(job.backupSetId), state.label))}</h3>
      <p class="dlg-sub">${esc(word("JobDialog_Lead", fmtWhen(job.startedAt)))}</p>
      <pre class="report">${jobReport(job, snapshot).map(line => typeof line === "string" ? esc(line)
        : `<span${saidIn(line.language)}>${esc(line.said)}</span>`).join("\n")}</pre>
      <div class="dlg-actions">
        ${job.snapshotId ? `
          <button type="button" class="btn" data-action="job-changes" data-job="${esc(job.id)}">${esc(word("JobDialog_Changes"))}</button>
          <button type="button" class="btn" data-action="job-failures" data-job="${esc(job.id)}">${esc(word("JobDialog_Failures"))}</button>
          <button type="button" class="btn" data-action="browse" data-snapshot="${esc(job.snapshotId)}" data-set-id="${esc(job.backupSetId)}">${esc(word("JobDialog_Browse"))}</button>` : ""}
        <button type="button" class="btn primary" data-action="close-dialog">${esc(word("Report_Close"))}</button>
      </div>
      </div>`);
  },

  async "job-changes"(el) {
    const job = S.jobs.find(j => j.id === el.dataset.job);
    const source = await unlockSource(() => setById(job?.backupSetId), word("Gate_ForChanges"));
    if (!source) return;
    try {
      const result = await run(
        { command: "job_changes", jobId: el.dataset.job, source },
        { errToast: word("JobChanges_Refused") });
      if (result?.result !== "job_changes") { closeDialog(); return; }
      const report = jobChangesReport(result);
      reportDialog(word("JobChanges_Title", result.setName),
        [report.summary, "", ...(report.detail ? report.detail.split("\n") : [])],
        word("JobChanges_Lead"));
    } finally {
      run({ command: "close_restore_source", sourceId: source });
    }
  },

  async "job-failures"(el) {
    const job = S.jobs.find(j => j.id === el.dataset.job);
    const source = await unlockSource(() => setById(job?.backupSetId), word("Gate_ForFailures"));
    if (!source) return;
    try {
      const result = await run(
        { command: "job_failures", jobId: el.dataset.job, source },
        { errToast: word("JobFailures_Refused") });
      if (result?.result !== "job_failures") { closeDialog(); return; }
      // A failure's reason is the service's name for it, as the command line
      // prints it; its detail is what the backup said, kept in the snapshot
      // in no language it names (ADR-0238 Amendment 5).
      const lines = result.failures === 0
        ? [word("JobFailures_None")]
        : result.sample.map(f => ({
          html: `${esc(f.path)}\n  ${wordHtml("JobFailures_Why", esc(f.reason), `<span${saidIn(null)}>${esc(f.detail)}</span>`)}`,
        }));
      const unshown = result.failures - result.sample.length;
      const more = unshown > 0 ? [counted(unshown, "JobFailures_More", fmtCount(unshown))] : [];
      reportDialog(word("JobFailures_Title", result.setName),
        [counted(result.failures, "JobFailures_Count", fmtCount(result.failures)), "", ...lines, ...more],
        word("JobFailures_Lead"));
    } finally {
      run({ command: "close_restore_source", sourceId: source });
    }
  },

  // A full walk asked for by hand (contract 1.112): every folder looked in,
  // as when the set's full walk falls due, and no unchanged file read again.
  async "backup-walk"(el) {
    await withBusy(el, async () => {
      const result = await run(
        { command: "run_backup", setName: el.dataset.set, full: false, walkInFull: true },
        { errToast: word("Backup_Refused") });
      if (result?.result === "job_accepted") {
        toast("ok", word("Backup_WalkQueued", el.dataset.set, result.jobId), { words: true });
        refreshJobs();
        location.hash = "#jobs";
      }
    });
  },

  "backup-full"(el) {
    const name = el.dataset.set;
    openDialog(`
      <div id="full-backup-confirm"${inWords()}>
      <h3>${esc(word("FullBackup_Title", name))}</h3>
      <p class="dlg-sub">${esc(word("FullBackup_Lead", word("Set_WalkEveryFolder")))}</p>
      <div class="dlg-actions">
        <button type="button" class="btn" data-action="close-dialog">${esc(word("Confirming_Cancel"))}</button>
        <button type="button" class="btn primary" data-action="backup-full-go" data-set="${esc(name)}">${esc(word("FullBackup_Go"))}</button>
      </div>
      </div>`);
  },

  async "backup-full-go"(el) {
    await withBusy(el, async () => {
      const result = await run(
        { command: "run_backup", setName: el.dataset.set, full: true },
        { errToast: word("Backup_Refused") });
      if (result?.result === "job_accepted") {
        closeDialog();
        toast("ok", word("Backup_FullQueued", el.dataset.set, result.jobId), { words: true });
        refreshJobs();
        location.hash = "#jobs";
      }
    });
  },

  "restart-service"() {
    openDialog(`
      <div id="restart-confirm"${inWords()}>
      <h3>${esc(word("Restart_Title"))}</h3>
      <p class="dlg-sub">${esc(word("Restart_Lead"))}</p>
      <label class="field" for="confirm-word">${wordHtml("Confirming_Type", "<b>restart</b>")}</label>
      <input type="text" id="confirm-word" class="confirm-word" autocomplete="off" spellcheck="false"
             data-action-input="confirm-word" data-word="restart" data-enables="restart-service-go">
      <div class="dlg-actions">
        <button type="button" class="btn" data-action="close-dialog">${esc(word("Confirming_Cancel"))}</button>
        <button type="button" class="btn danger" id="restart-service-go" data-action="restart-service-go" disabled>${esc(word("Restart_Go"))}</button>
      </div>
      </div>`);
    document.getElementById("confirm-word").focus();
  },

  async "restart-service-go"(el) {
    await withBusy(el, async () => {
      const result = await run({ command: "restart_service" }, { errToast: word("Restart_Refused") });
      if (result?.result === "acknowledged") {
        closeDialog();
        toast("ok", word("Restart_Commanded"), { words: true });
        // The restart signs everybody out by design (FR-USR-003): drop this
        // browser's dead session now rather than discovering it refusal by
        // refusal while the pollers reconnect.
        sessionExpired();
      }
    });
  },

  "unpair-open"(el) {
    const fingerprint = el.dataset.fingerprint;
    const label = el.dataset.label;
    const known = S.destinations.find(destination =>
      destination.kind === "peer" && destination.fingerprint === fingerprint)?.endpoint ?? "";
    openDialog(`<div id="unpair-editor"${inWords()}>
      <h3>${esc(word("Unpair_Title", label))}</h3>
      <p class="dlg-sub">${esc(word("Unpair_Lead"))}</p>
      <label class="field" for="unpair-endpoint">${esc(word("Unpair_Endpoint"))} <span class="plain">${esc(word("Unpair_EndpointNote"))}</span></label>
      <input type="text" id="unpair-endpoint" class="mono" value="${esc(known)}" spellcheck="false" placeholder="192.168.1.20:9420">
      <label class="check-row"><input type="checkbox" id="unpair-notify" checked> ${esc(word("Unpair_Notify"))}</label>
      <label class="field" for="confirm-word">${wordHtml("Peer_TypeToConfirm", `<b>${esc(label)}</b>`)}</label>
      <input type="text" id="confirm-word" class="confirm-word" autocomplete="off" spellcheck="false"
             data-action-input="confirm-word" data-word="${esc(label.toLowerCase())}" data-enables="unpair-go">
      <div class="dlg-actions">
        <button type="button" class="btn" data-action="close-dialog">${esc(word("Peer_Cancel"))}</button>
        <button type="button" class="btn danger" id="unpair-go" data-action="unpair-go" data-fingerprint="${esc(fingerprint)}" disabled>${esc(word("Unpair_Go"))}</button>
      </div></div>`);
    document.getElementById("confirm-word").focus();
  },

  async "unpair-go"(el) {
    const endpoint = document.getElementById("unpair-endpoint").value.trim();
    const notify = document.getElementById("unpair-notify").checked;
    await withBusy(el, async () => {
      const result = await run({
        command: "unpair",
        fingerprint: el.dataset.fingerprint,
        notify,
        endpoint: endpoint || null,
      }, { errToast: word("Unpair_Refused") });
      if (result?.result === "configuration_change") {
        closeDialog();
        reportDialog(word("Unpair_Done"), result.lines);
        refreshConfigData(); refreshStatus();
      }
    });
  },

  // The operator's re-attribution (ADR-0053 §3, contract 1.31): hand a
  // replica stored here to a different paired device. Only devices that
  // store here are offered — a destination we store at holds nothing here —
  // and never the current owner.
  "reattribute-open"(el) {
    const repository = el.dataset.repository;
    const owner = el.dataset.owner;
    const candidates = S.pairings.filter(pairing =>
      pairing.role !== "stores-for-us" && pairing.fingerprint !== owner);
    openDialog(`<div id="reattribute-editor"${inWords()}>
      <h3>${esc(word("Repoint_Title", repository.slice(0, 12)))}</h3>
      <p class="dlg-sub">${esc(word("Repoint_Lead"))}</p>
      <p class="sub">${wordHtml("Repoint_Current", `<b>${esc(el.dataset.label)}</b>`, `<span class="mono">${esc(owner.slice(0, 10))}…</span>`)}</p>
      ${candidates.length ? `
      <label class="field" for="reattribute-to">${esc(word("Repoint_To"))}</label>
      <select id="reattribute-to">
        ${candidates.map(pairing => `<option value="${esc(pairing.fingerprint)}">${esc(word("Peer_Choice", pairing.label, pairing.fingerprint.slice(0, 12)))}</option>`).join("")}
      </select>
      <label class="field" for="confirm-word">${wordHtml("Peer_TypeToConfirm", "<b>re-point</b>")}</label>
      <input type="text" id="confirm-word" class="confirm-word" autocomplete="off" spellcheck="false"
             data-action-input="confirm-word" data-word="re-point" data-enables="reattribute-go">`
      : `<p class="sub">${esc(word("Repoint_None"))}</p>`}
      <div class="dlg-actions">
        <button type="button" class="btn" data-action="close-dialog">${esc(word("Peer_Cancel"))}</button>
        ${candidates.length ? `<button type="button" class="btn danger" id="reattribute-go" data-action="reattribute-go" data-repository="${esc(repository)}" disabled>${esc(word("Repoint_Go"))}</button>` : ""}
      </div></div>`);
    document.getElementById("confirm-word")?.focus();
  },

  async "reattribute-go"(el) {
    const fingerprint = document.getElementById("reattribute-to").value;
    await withBusy(el, async () => {
      const result = await run({
        command: "reattribute_replica",
        repositoryId: el.dataset.repository,
        fingerprint: fingerprint,
      }, { errToast: word("Repoint_Refused") });
      if (result?.result === "configuration_change") {
        closeDialog();
        reportDialog(word("Repoint_Done"), result.lines);
        refreshConfigData(); refreshNotices(); refreshStatus();
      }
    });
  },

  // A claim held for this machine's operator (FR-DR-005, contract 1.41),
  // reached from the replica's row and from the notice the claim raised.
  // The claimant proved the owner's passphrase and reads the replica
  // already; acknowledging lets it delete from it as well, still held to
  // its pairing's floor. The typed word is about intent: the claimant may
  // be the owner's rebuilt machine, or whoever took the passphrase.
  "claim-ack-open"(el) {
    const repository = el.dataset.repository;
    const row = S.attributions.find(candidate => candidate.repositoryId === repository);
    const claimant = row ? row.ownerLabel ?? `${row.ownerFingerprint.slice(0, 10)}…` : null;
    openDialog(`<div id="claim-ack"${inWords()}>
      <h3>${esc(word("Claim_Title", repository.slice(0, 12)))}</h3>
      <p class="dlg-sub">${esc(word("Claim_Lead"))}</p>
      ${claimant ? `<p class="sub">${wordHtml("Claim_By", `<b>${esc(claimant)}</b>`)}</p>` : ""}
      <label class="field" for="confirm-word">${wordHtml("Peer_TypeToConfirm", "<b>acknowledge</b>")}</label>
      <input type="text" id="confirm-word" class="confirm-word" autocomplete="off" spellcheck="false"
             data-action-input="confirm-word" data-word="acknowledge" data-enables="claim-ack-go">
      <div class="dlg-actions">
        <button type="button" class="btn" data-action="close-dialog">${esc(word("Peer_Cancel"))}</button>
        <button type="button" class="btn danger" id="claim-ack-go" data-action="claim-ack-go" data-repository="${esc(repository)}" disabled>${esc(word("Claim_Go"))}</button>
      </div></div>`);
    document.getElementById("confirm-word")?.focus();
  },

  async "claim-ack-go"(el) {
    await withBusy(el, async () => {
      const result = await run({
        command: "acknowledge_replica_claim",
        repositoryId: el.dataset.repository,
      }, { errToast: word("Claim_Refused") });
      if (result?.result === "configuration_change") {
        closeDialog();
        reportDialog(word("Claim_Done"), result.lines);
        refreshConfigData(); refreshNotices(); refreshStatus();
      }
    });
  },

  // The files a notice left out (FR-WOR-007, ADR-0089 Amendment 1): the
  // notice counts what it found, and its names are a look at the backup's
  // files like any other — unlocked with the set's passphrase, then closed.
  async "notice-names"(el) {
    const source = await unlockSource(() => setById(el.dataset.set), word("Gate_ForNotice"));
    if (!source) return;
    try {
      const result = await run(
        { command: "notice_names", noticeId: el.dataset.id, source },
        { errToast: word("NoticeAct_NamesRefused") });
      if (result?.result !== "notice_names") { closeDialog(); return; }
      reportDialog(word("NoticeAct_Names"), result.names, word("NoticeAct_NamesLead"));
    } finally {
      run({ command: "close_restore_source", sourceId: source });
    }
  },

  async "notice-ack"(el) {
    await withBusy(el, async () => {
      const result = await run(
        { command: "acknowledge_notice", id: el.dataset.id },
        { errToast: word("NoticeAct_AckRefused") });
      if (result) { await refreshNotices(); refreshStatus(); }
    });
  },

  // The staging-retirable notice's act (ADR-0046, contract 1.18): delete a
  // migrated direct-ship set's staging archive. The service refuses while
  // staging holds anything no destination has, so the typed confirmation is
  // about intent, not the safety check.
  async "retire-staging"(el) {
    const setId = (el.dataset.key ?? "").split(":")[1] ?? "";
    if (!S.sets.length) await refreshSets();
    const set = S.sets.find(s => s.id === setId);
    if (!set) { toast("bad", word("NoticeAct_SetGone"), { words: true }); return; }
    openDialog(`
      <div id="retire-staging-confirm"${inWords()}>
      <h3>${esc(word("Retire_Title", set.name))}</h3>
      <p class="dlg-sub">${esc(word("Retire_Lead"))}</p>
      <label class="field" for="confirm-word">${wordHtml("Confirming_Type", "<b>retire</b>")}</label>
      <input type="text" id="confirm-word" class="confirm-word" autocomplete="off" spellcheck="false"
             data-action-input="confirm-word" data-word="retire" data-enables="retire-staging-go">
      <div class="dlg-actions">
        <button type="button" class="btn" data-action="close-dialog">${esc(word("Confirming_Cancel"))}</button>
        <button type="button" class="btn danger" id="retire-staging-go" data-action="retire-staging-go"
                data-set="${esc(set.name)}" disabled>${esc(word("Retire_Go"))}</button>
      </div>
      </div>`);
    document.getElementById("confirm-word").focus();
  },

  async "retire-staging-go"(el) {
    await withBusy(el, async () => {
      const result = await run(
        { command: "retire_staging", setName: el.dataset.set },
        { errToast: word("Retire_Refused") });
      if (result?.result === "configuration_change") {
        reportDialog(word("Retire_Done"), result.lines);
        await refreshNotices(); refreshStatus();
      }
    });
  },

  // The format-upgradable notice's act (ADR-0066, contract 1.36): append a
  // signed record so the set writes the latest format from its next blob or
  // index delta. The typed confirmation is about intent — nothing removes the
  // record and nothing rewrites a blob that is already sealed.
  async "upgrade-format"(el) {
    const setId = (el.dataset.key ?? "").split(":")[1] ?? "";
    if (!S.sets.length) await refreshSets();
    const set = S.sets.find(s => s.id === setId);
    if (!set) { toast("bad", word("NoticeAct_SetGone"), { words: true }); return; }
    openDialog(`
      <div id="upgrade-format-confirm"${inWords()}>
      <h3>${esc(word("Upgrade_Title", set.name))}</h3>
      <p class="dlg-sub">${esc(word("Upgrade_Lead"))}</p>
      <label class="field" for="confirm-word">${wordHtml("Confirming_Type", "<b>upgrade</b>")}</label>
      <input type="text" id="confirm-word" class="confirm-word" autocomplete="off" spellcheck="false"
             data-action-input="confirm-word" data-word="upgrade" data-enables="upgrade-format-go">
      <div class="dlg-actions">
        <button type="button" class="btn" data-action="close-dialog">${esc(word("Confirming_Cancel"))}</button>
        <button type="button" class="btn danger" id="upgrade-format-go" data-action="upgrade-format-go"
                data-set="${esc(set.name)}" disabled>${esc(word("Upgrade_Go"))}</button>
      </div>
      </div>`);
    document.getElementById("confirm-word").focus();
  },

  async "upgrade-format-go"(el) {
    await withBusy(el, async () => {
      const result = await run(
        { command: "upgrade_set_format", setName: el.dataset.set },
        { errToast: word("Upgrade_Refused") });
      if (result?.result === "configuration_change") {
        reportDialog(word("Upgrade_Done"), result.lines);
        await refreshNotices(); refreshStatus();
      }
    });
  },

  async "notice-ack-all"(el) {
    await withBusy(el, async () => {
      for (const notice of (S.notices ?? []).filter(current => !current.acknowledgedAt)) {
        await run({ command: "acknowledge_notice", id: notice.id }, { errToast: word("NoticeAct_AckRefused") });
      }
      await refreshNotices(); refreshStatus();
    });
  },

  async "notice-history"(el) {
    S.noticesHistory = !S.noticesHistory;
    await withBusy(el, refreshNotices);
  },

  "close-dialog"() { closeDialog(); },
};

/* ---------------------------------------------------------------- configuration */

// The editor's draft. Rules are the source of truth; the tree and the chips
// are two renderings of them, and the raw editor is the escape hatch for
// anything the tree cannot say.
let E = null;

async function refreshConfigData() {
  const [destinations, pairings, invites] = await Promise.all([
    run({ command: "list_destinations" }),
    run({ command: "list_pairings" }),
    run({ command: "list_pairing_invites" }),
  ]);
  if (destinations?.result === "destinations") S.destinations = destinations.destinations;
  if (pairings?.result === "pairings") S.pairings = pairings.pairings;
  if (invites?.result === "pairing_invites") S.invites = invites.invites;
  // The replicas stored here (contract 1.31, ADR-0053 §3). Asked for
  // directly rather than through run(): a service that predates the verb,
  // or a paired remote one, refuses it by name, and that is an empty table
  // — not a toast on every refresh.
  const attributions = await api({ command: "list_replica_attributions" }).catch(() => null);
  S.attributions = attributions?.result === "replica_attributions" ? attributions.attributions : [];
  // The installation's own settings (contract 1.44), asked for the same way:
  // a service older than the verb refuses it by name, and that is no card.
  const settings = await api({ command: "get_service_settings" }).catch(() => null);
  S.serviceSettings = settings?.result === "service_settings" ? settings : null;
  await refreshSets();
  if (S.view === "config") renderConfigBody();
  if (S.view === "maintenance") refreshReceipts();
  if (S.view === "maintenance") refreshRestoreReceipts();
}

// The receipts filed here (contract 1.33; ADR-0063, ADR-0064): what peers
// attested under their own signatures. Read on entering the Maintenance
// view and never by the pollers — an audit listing changes when a pass
// runs, not second by second — and asked for directly rather than through
// run(): a service that predates the verb refuses it by name, and that is
// an empty card, not a toast on every visit.
async function refreshReceipts() {
  const listed = await api({ command: "list_receipts", limit: RECEIPTS_SHOWN }).catch(() => null);
  S.receipts = listed?.result === "receipts_listed" ? listed.receipts : [];
  S.receiptsTotal = listed?.result === "receipts_listed" ? (listed.total ?? 0) : 0;
  if (S.view === "maintenance") renderReceiptsCard();
}

// The restores the service kept receipts for (contract 1.73, ADR-0125), read
// as the peers' receipts are: on entering the Maintenance view, never by the
// pollers, and asked directly, since a service before the verb refuses it by
// name and that is an empty card, not a toast on every visit.
async function refreshRestoreReceipts() {
  const listed = await api({ command: "list_restore_receipts", limit: RESTORE_RECEIPTS_SHOWN }).catch(() => null);
  S.restoreReceipts = listed?.result === "restore_receipts" ? listed.receipts : [];
  S.restoreReceiptsTotal = listed?.result === "restore_receipts" ? (listed.total ?? 0) : 0;
  if (S.view === "maintenance") renderRestoreReceiptsCard();
}

function renderConfig() {
  const el = document.getElementById("view-config");
  el.innerHTML = `
    <h2 tabindex="-1">${esc(word("View_Configuration"))}</h2>
    <p class="view-sub">${esc(word("Config_Lead"))}</p>
    <div id="config-body"></div>`;
  renderConfigBody();
}

function retentionSummary(policy) {
  if (!policy) return word("Retention_Everything");
  const parts = [];
  if (policy.keepDaily) parts.push(word("Retention_Daily", policy.keepDaily));
  if (policy.keepWeekly) parts.push(word("Retention_Weekly", policy.keepWeekly));
  if (policy.keepMonthly) parts.push(word("Retention_Monthly", policy.keepMonthly));
  if (policy.minGenerations) parts.push(word("Retention_AtLeast", policy.minGenerations));
  // The deleted-file duration only keeps more, so beside no rule it says nothing.
  if (policy.keepDeletedDays && parts.length) parts.push(word("Retention_Deleted", policy.keepDeletedDays));
  return parts.length ? word("Retention_Summary", parts.join("/")) : word("Retention_Everything");
}

// What a pairing records of a peer, a token of the service's: one the page
// does not know is shown as it came.
const PAIRING_ROLE = {
  "stores-here": word("Role_StoresHere"),
  "stores-for-us": word("Role_StoresForUs"),
  "both": word("Role_Both"),
};

// The installation's own settings (contract 1.44, ADR-0037 Amendment 1):
// the control ADR-0069 §8 and ADR-0074 §7 named as owed. The pool is sized
// when the service starts, so a width saved but not yet running is said
// rather than shown as if it were in force.
function serviceSettingsCard() {
  const s = S.serviceSettings;
  if (!s) return "";
  const stored = s.maxConcurrentBackups ?? 2;
  const waiting = stored !== s.effectiveMaxConcurrentBackups;
  return `
    <div class="cfg-section">
      <div class="cfg-head"><h3>${esc(word("Settings_Heading"))}</h3></div>
      <div class="card">
        <div class="field-row wrap">
          <label class="mini">${esc(word("Settings_Window", "22:00-06:00"))} <input type="text" id="svc-window"
            value="${esc(s.backgroundWindow ?? "")}" placeholder="${esc(word("Settings_WindowPlaceholder", "22:00-06:00"))}"></label>
          <label class="mini">${esc(word("Settings_ReadLimit", "40 MiB/s"))} <input type="text" id="svc-read-limit"
            value="${esc(s.backgroundReadLimit ?? "")}" placeholder="${esc(word("Settings_LimitPlaceholder", "40 MiB/s"))}"></label>
          <label class="mini">${esc(word("Settings_MaxBackups", "2"))} <input type="text" id="svc-max-backups" class="num"
            value="${esc(s.maxConcurrentBackups ?? "")}" placeholder="2"></label>
          <label class="mini">${esc(word("Settings_CpuLimit", "25%"))}
            <input type="text" id="svc-cpu-limit"
            value="${esc(s.backgroundCpuLimit ?? "")}" placeholder="${esc(word("Settings_LimitPlaceholder", "25%"))}"></label>
          <label class="mini">${esc(word("Settings_WriteBehind", "256 MiB", "0 B", "1 GiB"))} <input type="text" id="svc-write-behind-room"
            value="${esc(s.writeBehindRoom ?? "")}" placeholder="${esc(word("Settings_WriteBehindPlaceholder", "1 GiB", "256 MiB", "0 B"))}"></label>
        </div>
        ${waiting ? `<p class="sub">${esc(word("Settings_PoolWaiting", s.effectiveMaxConcurrentBackups))}</p>` : ""}
        <div class="actions-row">
          <button type="button" class="btn small primary" data-action="svc-settings-save">${esc(word("Settings_Save"))}</button>
        </div>
      </div>
    </div>`;
}

// What each configuration body was last drawn with. A drawing replaces
// every control in it, and a press begun on a button and released on its
// replacement fires no click, so a refresh that would draw the same markup
// draws nothing. Keyed by the element, because opening the view makes a
// new one, which is always drawn.
const configBodyMarkup = new WeakMap();

function drawConfigBody() {
  const host = document.getElementById("config-body");
  if (!host) return;

  const sets = S.sets.map(set => `
    <div class="card">
      <h3>${esc(set.name)} <span class="chip">${esc(retentionSummary(set.retention))}</span></h3>
      <p class="sub mono">${rootsOf(set).map(esc).join("<br>")}</p>
      <p class="sub">${esc(set.schedule ? word("Config_Runs", set.schedule) : word("Set_ManualOnly"))}
         ${set.includeRules.length ? `· ${esc(counted(set.includeRules.length, "Config_IncludeRules", fmtCount(set.includeRules.length)))}` : ""}
         ${set.excludeRules.length ? `· ${esc(counted(set.excludeRules.length, "Config_ExcludeRules", fmtCount(set.excludeRules.length)))}` : ""}</p>
      <div>${set.destinations.map(name => `<span class="chip">${said("→", word("Config_To"))} ${esc(name)}</span>`).join(" ")}</div>
      <div class="actions-row">
        <button type="button" class="btn small" data-action="cfg-edit-set" data-name="${esc(set.name)}">${esc(word("Config_Edit"))}</button>
        <button type="button" class="btn small" data-action="cfg-write-only" data-name="${esc(set.name)}">${esc(word("Config_WriteOnly"))}</button>
        <button type="button" class="btn small" data-action="cfg-delete-set" data-name="${esc(set.name)}">${esc(word("Config_Remove"))}</button>
      </div>
    </div>`).join("");

  const destinations = S.destinations.map(destination => `
    <tr>
      <td><b>${esc(destination.name)}</b>
          ${destination.addressDefect ? `<div class="detail">${badge({ cls: "warn", icon: "⚠" }, word("Config_AddressDefect"))} ${esc(destination.addressDefect)}</div>` : ""}
          ${isObjectStore(destination) && destination.accessKeyStored === false ? `<div class="detail">${badge({ cls: "warn", icon: "⚠" }, destination.kind === "azure-blob" ? word("Config_NoCredential") : word("Config_NoAccessKey"))} ${esc(word("Config_NothingSentUntilStored"))}</div>` : ""}
          ${signatureLapsed(destination) ? `<div class="detail">${badge({ cls: "warn", icon: "⚠" }, word("Config_SignatureExpired"))} ${esc(word("Config_NothingSentUntilRenewed"))}</div>` : ""}</td>
      <td>${esc(destination.kind)}</td>
      <td class="mono detail">${esc(destinationAddress(destination))}</td>
      <td class="detail">${esc(destination.failureDomain == null ? word("Config_Derived") : FAILURE_DOMAIN[destination.failureDomain] ?? destination.failureDomain)}</td>
      <td>
        <button type="button" class="btn small" data-action="cfg-edit-dest" data-id="${esc(destination.id)}">${esc(word("Config_Edit"))}</button>
        ${destination.kind === "local-path" || isObjectStore(destination) ? `<button type="button" class="btn small" data-action="dest-discover" data-name="${esc(destination.name)}">${esc(word("Config_FindBackups"))}</button>` : ""}
        <button type="button" class="btn small" data-action="cfg-delete-dest" data-name="${esc(destination.name)}">${esc(word("Config_Remove"))}</button>
      </td>
    </tr>`).join("");

  const pairings = S.pairings.map(pairing => `
    <tr>
      <td class="mono" title="${esc(pairing.fingerprint)}">${esc(pairing.fingerprint.slice(0, 12))}…</td>
      <td>${esc(pairing.label)}</td>
      <td class="detail">${esc(PAIRING_ROLE[pairing.role] ?? pairing.role)}</td>
      <td class="detail">${esc(rel(pairing.pairedAt))}</td>
      <td><button type="button" class="btn small" data-action="unpair-open"
            data-fingerprint="${esc(pairing.fingerprint)}" data-label="${esc(pairing.label)}">${esc(word("Config_EndPairing"))}</button></td>
    </tr>`).join("");

  // Whose each stored replica is, and whether its owner's passphrase can
  // move it. The Re-point control is the operator's override (ADR-0053 §3):
  // for the Owner alone, and only on a replica recorded without a claim
  // key — one that carries a key is its owner's to claim, and the service
  // refuses the override for it anyway. A replica a claim moved is held
  // (FR-DR-005): its claimant reads it and may not delete from it until the
  // Owner acknowledges the claim, which is the row's other control.
  const attributions = S.attributions.map(row => `
    <tr>
      <td class="mono" title="${esc(row.repositoryId)}">${esc(row.repositoryId.slice(0, 12))}…</td>
      <td>${row.ownerLabel ? esc(row.ownerLabel) : `<span class="detail">${esc(word("Config_NoPairing"))}</span>`}
          <span class="mono detail" title="${esc(row.ownerFingerprint)}">${esc(row.ownerFingerprint.slice(0, 10))}…</span>
          ${row.claimAwaitingAcknowledgement ? `<span class="badge warn"
             title="${esc(word("Config_ClaimHeldTitle"))}">${esc(word("Config_ClaimHeld"))}</span>` : ""}</td>
      <td class="detail">${esc(row.claimable ? word("Config_ClaimableByOwner") : word("Config_ClaimableByOperator"))}</td>
      <td>${S.signedInRole === "Owner" && row.claimAwaitingAcknowledgement
        ? `<button type="button" class="btn small" data-action="claim-ack-open"
             data-repository="${esc(row.repositoryId)}">${esc(word("Config_AcknowledgeClaim"))}</button>`
        : ""}${S.signedInRole === "Owner" && row.claimable === false
        ? `<button type="button" class="btn small" data-action="reattribute-open"
             data-repository="${esc(row.repositoryId)}" data-owner="${esc(row.ownerFingerprint)}"
             data-label="${esc(row.ownerLabel ?? row.ownerFingerprint.slice(0, 10))}">${esc(word("Config_RePoint"))}</button>`
        : ""}</td>
    </tr>`).join("");

  const invites = S.invites.map(invite => `
    <tr>
      <td class="mono">${esc(invite.inviteId)}</td>
      <td>${esc(invite.label)}</td>
      <td class="detail">${esc(PAIRING_ROLE[invite.role] ?? invite.role)}</td>
      <td class="detail">${invite.consumedBy
        ? wordHtml("Config_RedeemedBy", `<span class="mono">${esc(invite.consumedBy.slice(0, 10))}…</span>`)
        : esc(Number(invite.expiresAt) < Date.now() ? word("Config_Expired") : word("Config_Expires", fmtWhen(invite.expiresAt)))}</td>
      <td>${invite.consumedBy ? "" : `<button type="button" class="btn small" data-action="invite-revoke" data-id="${esc(invite.inviteId)}">${esc(word("Config_Revoke"))}</button>`}</td>
    </tr>`).join("");

  const markup = `
    <div class="cfg-section">
      <div class="cfg-head"><h3>${esc(word("Config_Sets"))}</h3>
        <button type="button" class="btn primary small" data-action="cfg-add-set" ${S.destinations.length ? "" : `disabled title="${esc(word("Config_AddSetFirst"))}"`}>＋ ${esc(word("Config_AddSet"))}</button>
      </div>
      ${S.sets.length ? `<div class="grid cols-2">${sets}</div>`
        : `<div class="card empty"><span class="big" aria-hidden="true">🗂</span>${esc(word("Config_NoSets"))}${S.destinations.length ? "" : `<br>${esc(word("Config_DestinationFirst"))}`}</div>`}
    </div>

    <div class="cfg-section">
      <div class="cfg-head"><h3>${esc(word("Config_Destinations"))}</h3>
        <span>
          <button type="button" class="btn small" data-action="dest-add-local">＋ ${esc(word("Config_AddLocal"))}</button>
          <button type="button" class="btn small" data-action="dest-add-peer" ${S.pairings.length ? "" : `disabled title="${esc(word("Config_PairFirst"))}"`}>＋ ${esc(word("Config_AddPeer"))}</button>
          <button type="button" class="btn small" data-action="dest-add-s3">＋ ${esc(word("Config_AddS3"))}</button>
          <button type="button" class="btn small" data-action="dest-add-azure-blob">＋ ${esc(word("Config_AddAzure"))}</button>
          <button type="button" class="btn small" data-action="invite-open">${ico("✉")} ${esc(word("Config_Invite"))}</button>
          <button type="button" class="btn small" data-action="pair-open">${ico("🔗")} ${esc(word("Config_Pair"))}</button>
        </span>
      </div>
      ${S.destinations.length ? `<div class="card"><div class="table-wrap"><table class="data">
          <thead><tr><th>${esc(word("Config_ColumnName"))}</th><th>${esc(word("Config_ColumnKind"))}</th><th>${esc(word("Config_ColumnAddress"))}</th><th>${esc(word("Config_ColumnFailureDomain"))}</th><th aria-label="${esc(word("Config_ColumnActions"))}"></th></tr></thead>
          <tbody>${destinations}</tbody></table></div></div>`
        : `<div class="card empty"><span class="big" aria-hidden="true">📦</span>${esc(word("Config_NoDestinations"))}</div>`}
    </div>

    ${serviceSettingsCard()}

    ${S.pairings.length ? `<div class="cfg-section">
      <div class="cfg-head"><h3>${esc(word("Config_Pairings"))}</h3></div>
      <div class="card"><div class="table-wrap"><table class="data">
        <thead><tr><th>${esc(word("Config_ColumnFingerprint"))}</th><th>${esc(word("Config_ColumnLabel"))}</th><th>${esc(word("Config_ColumnRole"))}</th><th>${esc(word("Config_ColumnPaired"))}</th><th aria-label="${esc(word("Config_ColumnActions"))}"></th></tr></thead>
        <tbody>${pairings}</tbody></table></div></div>
    </div>` : ""}

    ${S.attributions.length ? `<div class="cfg-section">
      <div class="cfg-head"><h3>${esc(word("Config_Replicas"))}</h3></div>
      <p class="sub">${esc(word("Config_ReplicasLead"))}</p>
      <div class="card"><div class="table-wrap"><table class="data">
        <thead><tr><th>${esc(word("Config_ColumnRepository"))}</th><th>${esc(word("Config_ColumnBelongsTo"))}</th><th>${esc(word("Config_ColumnReclaimable"))}</th><th aria-label="${esc(word("Config_ColumnActions"))}"></th></tr></thead>
        <tbody>${attributions}</tbody></table></div></div>
    </div>` : ""}

    ${S.invites.length ? `<div class="cfg-section">
      <div class="cfg-head"><h3>${esc(word("Config_Invites"))}</h3></div>
      <div class="card"><div class="table-wrap"><table class="data">
        <thead><tr><th>${esc(word("Config_ColumnId"))}</th><th>${esc(word("Config_ColumnFor"))}</th><th>${esc(word("Config_ColumnRole"))}</th><th>${esc(word("Config_ColumnState"))}</th><th aria-label="${esc(word("Config_ColumnActions"))}"></th></tr></thead>
        <tbody>${invites}</tbody></table></div></div>
    </div>` : ""}`;

  if (configBodyMarkup.get(host) === markup) return;
  configBodyMarkup.set(host, markup);
  host.innerHTML = markup;
}

/* ----- the set editor ----- */

function newDraft(set) {
  // The tree's selection is a set of marks: full path -> "on"|"off", where
  // an unmarked node inherits its nearest marked ancestor (default off).
  // Saved roots become "on" marks; literal anchored excludes are consumed
  // back into "off" marks; every other rule stays a hand-edited chip.
  const roots = set?.roots?.length ? set.roots.map(r => ({ path: r.path, label: r.label ?? null }))
    : set?.root ? [{ path: set.root, label: null }] : [];
  const marks = new Map(roots.map(root => [root.path, "on"]));
  const handIncludes = [...(set?.includeRules ?? [])];
  const handExcludes = [];
  for (const rule of set?.excludeRules ?? []) {
    const consumed = consumeExcludeAsMark(rule, roots, marks);
    if (!consumed) handExcludes.push(rule);
  }

  return {
    id: set?.id ?? Array.from(crypto.getRandomValues(new Uint8Array(16)))
      .map(byte => byte.toString(16).padStart(2, "0")).join(""),
    isNew: !set,
    name: set?.name ?? "",
    roots,                    // saved roots, for label continuity on save
    marks,
    handIncludes,
    handExcludes,
    schedule: set?.schedule ?? null,
    fullWalk: set?.fullWalk ?? null,   // null: the default, a week after the last
    destinations: new Set(set?.destinations ?? []),
    retention: set?.retention ?? null,
    overrides: { ...(set?.destinationRetention ?? {}) },
    priority: set?.priority ?? null,
    // No set stages (ADR-0233): a new set ships straight to its
    // destinations. An existing set shows the shape the service reports.
    directShip: set ? (set.directShip ?? false) : null,
    leaveOnlineOnly: set?.leaveOnlineOnly ?? false, // false: fetched, as every set before 1.89
    captureThroughVolumeSnapshot: set?.captureThroughVolumeSnapshot ?? false, // false: read live, as every set before 1.113
    touched: new Set(),       // sections staged by their dialogs, pending the one confirm
    tree: new Map(),          // full path -> {open, listing}; "" is the machine's drive list
    lastPreviewKey: null,     // what the live preview last compared, to skip no-op walks
  };
}

// A new set is made in steps; an existing one is changed a section at a
// time from its summary. Both edit the one draft, and both reach the service
// only through their last button.
function openSetEditor(set) {
  E = newDraft(set);
  if (E.isNew) {
    E.step = 0;      // the step on screen, an index into NEW_SET_STEPS
    E.reached = 0;   // the furthest step reached, so the indicator can return to it
    renderSetWizard();
  } else {
    renderSetSummary();
  }
}

// The raw schedule grammar, said as a person would ("every 4 hours",
// "daily at 02:30", "manual"). An unrecognised form is shown verbatim —
// hiding it would be worse than reading oddly.
function describeSchedule(schedule) {
  if (!schedule) return word("Schedule_Manual");
  const every = /^every (\d+)([mhd])$/.exec(schedule);
  if (every) {
    const n = Number(every[1]);
    if (every[2] === "m") return counted(n, "Schedule_EveryMinute", n);
    if (every[2] === "h") return counted(n, "Schedule_EveryHour", n);
    return counted(n, "Schedule_EveryDay", n);
  }
  const daily = /^daily at (.+)$/.exec(schedule);
  return daily ? word("Schedule_DailyAt", daily[1]) : schedule;
}

// A set's full walk in the schedule's words; none named is the default.
function describeFullWalk(fullWalk) {
  return fullWalk ? describeSchedule(fullWalk) : word("Schedule_FullWalkDefault");
}

// The retention policy as a sentence. Absent fields are "no rule"; with no
// rules at all the truth is stated plainly rather than as blanks.
function retentionProse(policy, overrides) {
  const kept = [];
  if (policy?.keepDaily != null) kept.push(word("Prose_Daily", policy.keepDaily));
  if (policy?.keepWeekly != null) kept.push(word("Prose_Weekly", policy.keepWeekly));
  if (policy?.keepMonthly != null) kept.push(word("Prose_Monthly", policy.keepMonthly));
  let text = kept.length ? word("Prose_Kept", fmtList(kept)) : "";
  const and = clause => { text = text ? word("Prose_And", text, clause) : clause; };
  if (policy?.minGenerations != null) and(counted(policy.minGenerations, "Prose_AtLeast", policy.minGenerations));
  // Beside no rule the duration has nothing to keep that is not kept already.
  if (text && policy?.keepDeletedDays) and(counted(policy.keepDeletedDays, "Prose_Deleted", policy.keepDeletedDays));
  if (!text) text = word("Prose_Everything");
  const named = Object.keys(overrides ?? {}).length;
  return named ? counted(named, "Prose_Overrides", named, text) : text;
}

// The landing view: what is set, per section, in prose — each with its own
// Change… dialog — and the one confirm at the end. Nothing reaches the
// service until that confirm; Cancel discards every staged change.
function renderSetSummary() {
  dialog.classList.add("wide");
  const pending = key => E.touched.has(key) ? ` <span class="chip accent">${esc(word("SetSummary_Changed"))}</span>` : "";
  const compiled = compileMarks();
  const roots = compiled.roots.length ? compiled.roots : E.roots;
  const ruleCount = E.handIncludes.length + E.handExcludes.length;
  const rows = [
    ["sec-schedule", "schedule", esc(word("SetSummary_Schedule", describeSchedule(E.schedule), describeFullWalk(E.fullWalk)))],
    ["sec-locations", "locations",
      roots.length
        ? roots.map(root => `<span class="mono" title="${esc(root.path)}">${esc(truncateMiddle(root.path, 58))}</span>`).join(" · ")
        : `<span class="subtle">${esc(word("SetSummary_NothingSelected"))}</span>`],
    ["sec-exclusions", "exclusions",
      ruleCount === 0 ? esc(word("SetSummary_NoRules"))
        : [...E.handExcludes.map(rule => esc(word("SetSummary_Exclude", rule))),
           ...E.handIncludes.map(rule => esc(word("SetSummary_Include", rule)))].join(" · ")],
    ["sec-destinations", "destinations",
      E.destinations.size ? esc(fmtList([...E.destinations])) : `<span class="subtle">${esc(word("SetSummary_NoDestinations"))}</span>`],
    ["sec-retention", "retention", esc(retentionProse(E.retention, E.overrides))],
    ["sec-other", "other",
      [E.priority != null ? word("SetSummary_Priority", E.priority) : word("SetSummary_DefaultPriority"),
       directShipOf(E) ? word("SetSummary_ShipsStraight") : word("SetSummary_Stages"),
       ...(E.leaveOnlineOnly ? [word("SetSummary_LeavesOnlineOnly")] : []),
       ...(E.captureThroughVolumeSnapshot ? [word("SetSummary_VolumeSnapshot")] : [])].map(esc).join(" · ")],
  ];

  openDialog(`
    <div id="set-summary"${inWords()}>
    <h3>${esc(word("SetSummary_Title"))}</h3>
    <p class="dlg-sub set-title-row"><b>${esc(E.name || word("SetSummary_Unnamed"))}</b>
      <button type="button" class="btn small" data-action="sec-name">${esc(word("SetSummary_Rename"))}</button>${pending("name")}</p>
    <div class="cfg-rows">
      ${rows.map(([action, key, value]) => `
      <div class="cfg-row">
        <div class="cfg-row-text"><b>${esc(word("SetSummary_Label", sectionTitle(key)))}</b> <span class="cfg-value">${value}</span>${pending(key)}</div>
        <button type="button" class="btn small" data-action="${action}">${esc(word("SetSummary_Change"))}</button>
      </div>`).join("")}
    </div>
    <div class="dlg-actions">
      <button type="button" class="btn" data-action="set-cancel-all">${esc(E.touched.size ? word("SetSummary_Discard") : word("SetSummary_Close"))}</button>
      <button type="button" class="btn primary" data-action="set-confirm-all"
        ${E.touched.size ? "" : "disabled"}>${esc(word("SetSummary_Confirm"))}</button>
    </div>
    </div>`);
}

/* ----- the new-set wizard (FR-SVC-022) ----- */
//
// What a set is called, what it backs up with the selection filters that
// narrow it, and where it goes, each answered before the next; then its
// exclusions, retention and other settings, any of which may be left as
// they stand. Every step stages into the same draft the summary edits, and
// Create sends the one upsert. A step asks the service about the draft as it
// is built, so a refusal the save would meet is said on the step that can
// resolve it, and holds that step until it is.

const NEW_SET_STEPS = [
  { key: "name", label: word("Wizard_StepName") },
  { key: "sources", label: word("Wizard_StepSources") },
  { key: "destinations", label: word("Wizard_StepDestinations") },
  { key: "exclusions", label: word("Wizard_StepExclusions"), optional: true },
  { key: "retention", label: word("Wizard_StepRetention"), optional: true },
  { key: "other", label: word("Wizard_StepOther"), optional: true },
];

// The last required step, from which Create is offered.
const LAST_REQUIRED_STEP = NEW_SET_STEPS.findLastIndex(step => !step.optional);

function renderSetWizard() {
  const index = E.step;
  const step = NEW_SET_STEPS[index];
  const last = index === NEW_SET_STEPS.length - 1;
  const canCreate = index >= LAST_REQUIRED_STEP;

  // Steps reached before are buttons back to them; the rest only say where
  // the walk goes.
  const steps = NEW_SET_STEPS.map((candidate, at) => {
    const label = candidate.optional ? word("Wizard_StepOptional", at + 1, candidate.label) : word("Wizard_Step", at + 1, candidate.label);
    const state = at === index ? "now" : at < index ? "done" : "";
    const done = state === "done" ? ` ${said("✓", word("Wizard_Done"))}` : "";
    return at !== index && at <= E.reached
      ? `<button type="button" class="rst-step ${state}" data-action="wiz-goto" data-step="${at}">${esc(label)}${done}</button>`
      : `<span class="rst-step ${state}"${at === index ? ` aria-current="step"` : ""}>${esc(label)}${done}</span>`;
  }).join("");

  // One size from the first step to the last, the steps and the buttons
  // fixed and only the step between them scrolling, so nothing moves as the
  // walk goes on. What Create leaves scrolls with the step: held still
  // beside it, the note and the steps could leave the step a sliver in a
  // short window with its text spaced out (ADR-0036 Amendment 15).
  const rest = canCreate && !last ? wizardRest(index) : "";
  openDialog(`
    <div id="set-editor" data-section="${step.key}"${inWords()}>
    <h3>${esc(word("Wizard_Title"))}</h3>
    <div class="rst-steps">${steps}</div>
    <div class="wiz-body">${wizardStepHtml(step.key)}${rest ? `<p class="subtle" id="wiz-rest">${esc(rest)}</p>` : ""}</div>
    <div class="dlg-actions">
      <button type="button" class="btn" data-action="set-cancel-all">${esc(word("Wizard_Cancel"))}</button>
      ${index > 0 ? `<button type="button" class="btn" data-action="wiz-back">${esc(word("Wizard_Back"))}</button>` : ""}
      ${last ? "" : `<button type="button" class="btn ${canCreate ? "" : "primary"}" data-action="wiz-next">${esc(word("Wizard_Next"))}</button>`}
      ${canCreate ? `<button type="button" class="btn primary" data-action="wiz-create">${esc(word("Wizard_Create"))}</button>` : ""}
    </div>
    </div>`);
  dialog.classList.add("wide", "wizard");

  if (step.key === "name") document.getElementById("set-name")?.focus();
  if (step.key === "sources") {
    renderTree(); renderSelectionSummary(); renderRuleChips(); validateDraftSoon(); expandToMarks();
  }
  if (step.key === "exclusions") renderRuleChips();
  if (["destinations", "exclusions", "other"].includes(step.key)) validateDraftSoon();
}

// Each step's body. The sections the summary edits are reused where a step
// is one of them; the sources step adds the include rules to the tree, and
// the exclusions step has the exclude rules alone.
function wizardStepHtml(key) {
  switch (key) {
    case "name":
      return `
        <p class="dlg-sub">${esc(word("Wizard_NameLead"))}</p>
        ${setSectionHtml("name")}`;

    case "sources":
      return `
        <p class="subtle">${esc(word("Wizard_SourcesLead"))}</p>
        <div id="sel-tree" class="tree"></div>
        <div id="sel-summary" class="subtle" role="status"></div>
        <label class="field" for="rule-new">${esc(word("Wizard_Filters"))} <span class="subtle">${esc(word("Wizard_FiltersOptional"))}</span></label>
        <p class="subtle">${esc(word("Wizard_FiltersLead"))}</p>
        ${ruleEditorHtml("include")}
        <div id="draft-defects" role="status"></div>
        <div class="field-row">
          <button type="button" class="btn small" data-action="preview-changes">${esc(word("Editor_Preview"))}</button>
        </div>
        <div id="change-preview" role="status"></div>`;

    case "exclusions":
      return `
        <p class="subtle">${esc(word("Wizard_ExclusionsLead"))}</p>
        ${ruleEditorHtml("exclude")}
        <div id="draft-defects" role="status"></div>`;

    case "other":
      return `
        <h4 class="field">${esc(word("SetSection_Schedule"))}</h4>
        ${setSectionHtml("schedule")}
        ${setSectionHtml("other")}`;

    default:
      return setSectionHtml(key); // destinations, retention
  }
}

// What Create leaves as it stands — the optional steps not yet reached, in
// the summary's own prose — so a set created early holds no surprise.
function wizardRest(index) {
  const ahead = key => NEW_SET_STEPS.findIndex(step => step.key === key) > index;
  const parts = [];
  if (ahead("exclusions")) {
    parts.push(word("Wizard_RestExclusions", E.handExcludes.length ? fmtList(E.handExcludes) : word("Wizard_RestNone")));
  }
  if (ahead("retention")) parts.push(word("Wizard_RestRetention", retentionProse(E.retention, E.overrides)));
  if (ahead("other")) {
    parts.push(word("Wizard_RestSchedule", describeSchedule(E.schedule)));
    parts.push(word("Wizard_RestFullWalk", describeFullWalk(E.fullWalk)));
    // No new set stages (ADR-0233).
    parts.push(word("Wizard_RestShips"));
  }
  return parts.length ? word("Wizard_Rest", parts.join(" · ")) : "";
}

// The first required step the draft leaves unanswered, or -1. Back keeps a
// half-made answer, so Create asks again rather than trusting the walk.
function firstUnansweredStep() {
  if (!E.name) return 0;
  if (compileMarks().roots.length === 0) return 1;
  if (E.destinations.size === 0) return 2;
  return -1;
}

// The service's word on the draft as it stands, asked now rather than on the
// debounce. False when it names a defect, which the step then shows. A
// service that cannot be asked holds nobody here: the save still judges.
async function wizardStepClear() {
  if (!document.getElementById("draft-defects")) return true;
  const result = await validateDraftNow();
  if (!result || result.defects.length === 0) return true;
  toast("warn", word("Toast_Resolve"), { words: true });
  return false;
}

/* ----- the per-section Change… dialogs ----- */

function sectionTitle(key) {
  return {
    name: word("SetSection_Name"), schedule: word("SetSection_Schedule"), locations: word("SetSection_Locations"),
    exclusions: word("SetSection_Exclusions"), destinations: word("SetSection_Destinations"),
    retention: word("SetSection_Retention"), other: word("SetSection_Other"),
  }[key];
}

// Each section's dialog body. One function so the whole vocabulary of what
// a set carries is readable in one place; the ids match what the section
// save reads and what the live pieces (tree, chips, previews) expect.
function setSectionHtml(key) {
  switch (key) {
    case "name":
      return `
        <label class="field" for="set-name">${esc(word("Editor_Name"))}</label>
        <input type="text" id="set-name" value="${esc(E.name)}" spellcheck="false" placeholder="${esc(word("Editor_NamePlaceholder"))}">`;

    case "schedule": {
      const scheduleMode = !E.schedule ? "manual"
        : /^every \d+[mhd]$/.test(E.schedule) ? "every"
        : /^daily at /.test(E.schedule) ? "daily" : "custom";
      const every = /^every (\d+)([mhd])$/.exec(E.schedule ?? "") ?? [null, "12", "h"];
      const daily = /^daily at (.+)$/.exec(E.schedule ?? "")?.[1] ?? "02:30";
      return `
        <div class="radio-row" role="group" aria-label="${esc(word("Editor_ScheduleGroup"))}">
          <label><input type="radio" name="sched-mode" value="manual" ${scheduleMode === "manual" ? "checked" : ""}> ${esc(word("Editor_Manual"))}</label>
          <label><input type="radio" name="sched-mode" value="every" ${scheduleMode === "every" ? "checked" : ""}> ${esc(word("Editor_Every"))}
            <input type="text" id="sched-n" class="num" aria-label="${esc(word("Editor_EveryLabel"))}" value="${esc(every[1])}">
            <select id="sched-unit" aria-label="${esc(word("Editor_UnitLabel"))}">${unitOptions(every[2])}</select></label>
          <label><input type="radio" name="sched-mode" value="daily" ${scheduleMode === "daily" ? "checked" : ""}> ${esc(word("Editor_DailyAt"))}
            <input type="time" id="sched-time" aria-label="${esc(word("Editor_DailyLabel"))}" value="${esc(daily)}"></label>
        </div>
        <div id="sched-preview" class="subtle" role="status"></div>
        ${fullWalkHtml()}
        <div id="draft-defects" role="status"></div>`;
    }

    case "locations":
      return `
        <p class="subtle">${esc(word("Editor_LocationsLead"))}</p>
        <div id="sel-tree" class="tree"></div>
        <div id="sel-summary" class="subtle" role="status"></div>
        <div id="draft-defects" role="status"></div>
        <div class="field-row">
          <button type="button" class="btn small" data-action="preview-changes">${esc(word("Editor_Preview"))}</button>
        </div>
        <div id="change-preview" role="status"></div>`;

    case "exclusions":
      return `
        <p class="subtle">${esc(word("Editor_ExclusionsLead"))}</p>
        <label class="field" for="rule-new">${esc(word("Editor_NewRule"))}</label>
        ${ruleFormHtml("exclude")}
        <div class="field-row">
          <input type="text" id="rule-new" class="mono" spellcheck="false" aria-describedby="rule-form"
            placeholder="${esc(word("Editor_RulePlaceholder", "*.iso", "node_modules"))}">
          <label class="mini">${esc(word("Editor_RuleKind"))} <select id="rule-list"><option value="exclude">${esc(word("Rule_Exclude"))}</option><option value="include">${esc(word("Rule_Include"))}</option></select></label>
          <button type="button" class="btn small" data-action="rule-add-raw">${esc(word("Editor_AddRule"))}</button>
        </div>
        <div id="rule-chips"></div>
        <div id="draft-defects" role="status"></div>`;

    case "destinations":
      return `
        <p class="subtle">${esc(word("Editor_DestinationsLead"))}</p>
        <div id="dest-list">${S.destinations.map(destination => renderDestChoice(destination)).join("")}</div>
        <div id="draft-defects" role="status"></div>`;

    case "retention": {
      const policy = E.retention ?? {};
      const field = (id, value) => `<input type="text" id="${id}" class="num" value="${value ?? ""}">`;
      return `
        <p class="subtle">${esc(word("Editor_RetentionLead"))}</p>
        <div class="ret-rows">
          <label class="ret-row">${wordHtml("Editor_KeepDaily", field("ret-daily", policy.keepDaily))}</label>
          <label class="ret-row">${wordHtml("Editor_KeepWeekly", field("ret-weekly", policy.keepWeekly))}</label>
          <label class="ret-row">${wordHtml("Editor_KeepMonthly", field("ret-monthly", policy.keepMonthly))}</label>
          <label class="ret-row">${wordHtml("Editor_KeepAtLeast", field("ret-min", policy.minGenerations))}</label>
          <label class="ret-row">${wordHtml("Editor_KeepDefer", field("ret-defer", policy.deferralDays))}</label>
          <label class="ret-row">${wordHtml("Editor_KeepDeleted", field("ret-deleted", policy.keepDeletedDays))}</label>
        </div>`;
    }

    case "other":
      return `
        <h4 class="field">${esc(word("Editor_Priority"))}</h4>
        <p class="subtle">${esc(word("Editor_PriorityLead"))}</p>
        <label class="mini">${esc(word("Editor_PriorityLabel"))} <input type="text" id="set-priority" class="num" value="${E.priority ?? ""}"></label>
        <h4 class="field">${esc(word("Editor_Shape"))}</h4>
        <p class="subtle">${esc(word("Editor_ShapeLead"))}</p>
        <h4 class="field">${esc(word("Editor_OnlineOnly"))}</h4>
        <p class="subtle">${esc(word("Editor_OnlineOnlyLead"))}</p>
        <label class="mini"><input type="checkbox" id="set-leave-online-only" ${E.leaveOnlineOnly ? "checked" : ""}>
          ${esc(word("Editor_OnlineOnlyLabel"))}</label>
        <h4 class="field">${esc(word("Editor_VolumeSnapshot"))}</h4>
        <p class="subtle" data-volume-snapshot-help>${esc(word("Editor_VolumeSnapshotLead"))}</p>
        <label class="mini"><input type="checkbox" id="set-capture-volume-snapshot" ${E.captureThroughVolumeSnapshot ? "checked" : ""}>
          ${esc(word("Editor_VolumeSnapshotLabel"))}</label>
        <div id="volume-report" class="volume-report" role="status"></div>`;
  }
}

// The units a schedule and a full walk are counted in, the one chosen selected.
function unitOptions(chosen) {
  return [["m", word("Editor_Minutes")], ["h", word("Editor_Hours")], ["d", word("Editor_Days")]]
    .map(([unit, said]) => `
              <option value="${unit}" ${chosen === unit ? "selected" : ""}>${esc(said)}</option>`).join("") + `
            `;
}

// The full walk, offered in the schedule's own choices (ADR-0189). A form the
// choices cannot show checks none of them, and is kept as the set has it.
function fullWalkHtml() {
  const mode = !E.fullWalk ? "default"
    : /^every \d+[mhd]$/.test(E.fullWalk) ? "every"
    : /^daily at /.test(E.fullWalk) ? "daily" : "custom";
  const every = /^every (\d+)([mhd])$/.exec(E.fullWalk ?? "") ?? [null, "7", "d"];
  const daily = /^daily at (.+)$/.exec(E.fullWalk ?? "")?.[1] ?? "02:00";
  return `
    <h4 class="field" id="fw-said">${esc(word("FullWalk_Heading"))}</h4>
    <p class="subtle">${esc(mode === "custom" ? word("FullWalk_LeadCustom", E.fullWalk) : word("FullWalk_Lead"))}</p>
    <div class="radio-row" role="group" aria-labelledby="fw-said">
      <label><input type="radio" name="fw-mode" value="default" ${mode === "default" ? "checked" : ""}> ${esc(word("Schedule_FullWalkDefault"))}</label>
      <label><input type="radio" name="fw-mode" value="every" ${mode === "every" ? "checked" : ""}> ${esc(word("Editor_Every"))}
        <input type="text" id="fw-n" class="num" aria-label="${esc(word("FullWalk_EveryLabel"))}" value="${esc(every[1])}">
        <select id="fw-unit" aria-label="${esc(word("FullWalk_UnitLabel"))}">${unitOptions(every[2])}</select></label>
      <label><input type="radio" name="fw-mode" value="daily" ${mode === "daily" ? "checked" : ""}> ${esc(word("Editor_DailyAt"))}
        <input type="time" id="fw-time" aria-label="${esc(word("FullWalk_DailyLabel"))}" value="${esc(daily)}"></label>
    </div>`;
}

// Sections whose controls mutate the draft live (the tree's marks, the rule
// chips, the destination checkboxes) are snapshotted on open so Cancel can
// mean it; the rest stage nothing until Save reads their inputs.
function snapshotSection(key) {
  switch (key) {
    case "locations": return { marks: new Map(E.marks), roots: E.roots.map(root => ({ ...root })) };
    case "exclusions": return { handIncludes: [...E.handIncludes], handExcludes: [...E.handExcludes] };
    case "destinations": return {
      destinations: new Set(E.destinations),
      overrides: Object.fromEntries(Object.entries(E.overrides).map(([name, policy]) => [name, { ...policy }])),
    };
    default: return null;
  }
}

function openSetSection(key, opener) {
  E.section = key;
  E.sectionSnapshot = snapshotSection(key);
  E.opener = placeOf(opener, dialog);
  openDialog(`
    <div id="set-editor" data-section="${esc(key)}"${inWords()}>
    <h3>${esc(sectionTitle(key))}</h3>
    ${setSectionHtml(key)}
    <div class="dlg-actions">
      <button type="button" class="btn" data-action="sec-cancel">${esc(word("Editor_Cancel"))}</button>
      <button type="button" class="btn primary" data-action="sec-save">${esc(word("Editor_Save"))}</button>
    </div>
    </div>`);
  dialog.classList.add("wide");

  if (key === "locations") { renderTree(); renderSelectionSummary(); validateDraftSoon(); expandToMarks(); }
  if (key === "exclusions") { renderRuleChips(); validateDraftSoon(); }
  if (key === "schedule" || key === "destinations" || key === "other") validateDraftSoon();
  if (key === "name") document.getElementById("set-name")?.focus();
}

// The one payload, built from the draft alone — every section dialog has
// already staged its values, so the confirm needs no DOM to read.
function payloadFromDraft() {
  const compiled = compileMarks();
  return {
    id: E.id, name: E.name,
    root: compiled.roots[0]?.path ?? "", // back-fill for anything pre-1.10 reading it
    roots: compiled.roots.map(root => ({ path: root.path, label: root.label })),
    schedule: E.schedule,
    // Always explicit from this editor (contract 1.82): null keeps what
    // stands, so the default is said as empty.
    fullWalk: E.fullWalk ?? "",
    includeRules: [...E.handIncludes],
    excludeRules: [...compiled.excludeRules, ...E.handExcludes],
    destinations: [...E.destinations],
    retention: E.retention,  // all-null clears; values set — always explicit from this editor
    destinationRetention: E.overrides,
    priority: E.priority,
    // No set stages (ADR-0233), and the editor offers no shape: a new set
    // is sent direct-ship, and an edit sends null, which keeps what stands.
    directShip: E.isNew ? true : null,
    // Always explicit from this editor (contract 1.89): null keeps what
    // stands, and the editor says what it shows.
    leaveOnlineOnly: E.leaveOnlineOnly,
    // Always explicit from this editor too (contract 1.113).
    captureThroughVolumeSnapshot: E.captureThroughVolumeSnapshot,
  };
}

// A section's inputs, staged into the draft: the summary's dialogs and the
// wizard's steps both come here. False, with a toast saying why, when they
// cannot be — a malformed number always, and an unanswered requirement
// unless the staging is lenient, as leaving a wizard step backwards is.
function stageSection(key, { lenient = false } = {}) {
  switch (key) {
    case "name": {
      const name = document.getElementById("set-name").value.trim();
      if (!lenient && !name) { toast("warn", word("Toast_NameNeeded"), { words: true }); return false; }
      // Set names are unique, compared exactly as the service compares them.
      if (!lenient && S.sets.some(set => set.name === name && set.id !== E.id)) {
        toast("warn", word("Toast_NameTaken", name), { words: true }); return false;
      }
      E.name = name;
      return true;
    }
    case "schedule":
      E.schedule = scheduleFromEditor();
      E.fullWalk = fullWalkFromEditor();
      return true;
    case "locations":
    case "sources":
      // The tree's marks and the filter chips staged as they changed.
      if (!lenient && compileMarks().roots.length === 0) {
        toast("warn", word("Toast_TickFolder"), { words: true }); return false;
      }
      endSourceScans();
      return true;
    case "exclusions":
      return true; // the chips already staged into the draft
    case "destinations": {
      if (!lenient && E.destinations.size === 0) {
        toast("warn", word("Toast_ChooseDestination"), { words: true }); return false;
      }
      const overrides = {};
      for (const name of E.destinations) {
        if (!document.querySelector(`[data-ovr-check="${CSS.escape(name)}"]`)?.checked) continue;
        const policy = {};
        for (const field of ["keepDaily", "keepWeekly", "keepMonthly", "minGenerations", "keepDeletedDays"]) {
          const raw = document.querySelector(`[data-ovr="${CSS.escape(name)}:${field}"]`)?.value.trim() ?? "";
          policy[field] = raw === "" ? emptyPolicyField(field) : Number(raw);
        }
        if (Object.values(policy).some(value => value !== null && !Number.isInteger(value))) {
          toast("warn", word("Toast_OverrideNotNumber", name), { words: true }); return false;
        }
        overrides[name] = policy;
      }
      E.overrides = overrides;
      return true;
    }
    case "retention": {
      const retention = readPolicyInputs(id => document.getElementById("ret-" + id)?.value);
      if (Object.values(retention).some(Number.isNaN)) {
        toast("warn", word("Toast_RetentionNotNumber"), { words: true });
        return false;
      }
      E.retention = retention;
      return true;
    }
    case "other": {
      const priorityRaw = document.getElementById("set-priority")?.value ?? "";
      const priority = intOrNull(priorityRaw);
      if (priorityRaw.trim() !== "" && priority === null) {
        toast("warn", word("Toast_PriorityNotNumber"), { words: true }); return false;
      }
      E.priority = priority;
      E.leaveOnlineOnly = document.getElementById("set-leave-online-only")?.checked ?? false;
      E.captureThroughVolumeSnapshot = document.getElementById("set-capture-volume-snapshot")?.checked ?? false;
      // The wizard's last step carries the schedule; the summary's Other
      // settings dialog does not, and leaves it as staged.
      if (document.querySelector("input[name=sched-mode]")) E.schedule = scheduleFromEditor();
      if (document.querySelector("input[name=fw-mode]")) E.fullWalk = fullWalkFromEditor();
      return true;
    }
    default:
      return false;
  }
}

function rerenderDestChoices() {
  const host = document.getElementById("dest-list");
  // A destination ticked draws the list again, and its box keeps the focus it
  // had (WCAG 3.2.2, ADR-0036 Amendment 28).
  if (host && E) keepPlace("dest-list", () => { host.innerHTML = S.destinations.map(destination => renderDestChoice(destination)).join(""); });
}

function renderDestChoice(destination) {
  const checked = E.destinations.has(destination.name);
  const override = E.overrides[destination.name];
  return `
    <div class="dest-choice">
      <label><input type="checkbox" data-dest-check="${esc(destination.name)}" ${checked ? "checked" : ""}>
        <b>${esc(destination.name)}</b> <span class="detail">${esc(destination.kind)}</span></label>
      ${checked ? `<label class="mini"><input type="checkbox" data-ovr-check="${esc(destination.name)}" ${override ? "checked" : ""}> ${esc(word("Choice_Override"))}</label>` : ""}
      ${checked && override ? `
        <div class="field-row wrap ovr-fields" data-ovr-for="${esc(destination.name)}">
          <label class="mini">${esc(word("Choice_Daily"))} <input type="text" class="num" data-ovr="${esc(destination.name)}:keepDaily" value="${override.keepDaily ?? ""}"></label>
          <label class="mini">${esc(word("Choice_Weekly"))} <input type="text" class="num" data-ovr="${esc(destination.name)}:keepWeekly" value="${override.keepWeekly ?? ""}"></label>
          <label class="mini">${esc(word("Choice_Monthly"))} <input type="text" class="num" data-ovr="${esc(destination.name)}:keepMonthly" value="${override.keepMonthly ?? ""}"></label>
          <label class="mini">${esc(word("Choice_MinGen"))} <input type="text" class="num" data-ovr="${esc(destination.name)}:minGenerations" value="${override.minGenerations ?? ""}"></label>
          <label class="mini">${esc(word("Choice_Deleted"))} <input type="text" class="num" data-ovr="${esc(destination.name)}:keepDeletedDays" value="${override.keepDeletedDays ?? ""}"></label>
        </div>` : ""}
    </div>`;
}

/* ----- selection tree (ADR-0040) ----- */
//
// The whole machine is the tree; checkboxes are the selection. A mark on a
// node overrides everything it inherits; unmarked nodes follow their nearest
// marked ancestor and default to off. The compiler below turns marks into
// what the contract speaks — roots plus exclude rules, never includes: the
// deepest fully-checked folder IS the root, so one root's selection can
// never force blanket includes on a sibling root.

function isUnder(child, parent) {
  if (child === parent) return false;
  return parent.endsWith("/") || parent.endsWith("\\")
    ? child.startsWith(parent)
    : child.startsWith(parent + "/") || child.startsWith(parent + "\\");
}

function relOf(child, parent) {
  const skip = parent.endsWith("/") || parent.endsWith("\\") ? parent.length : parent.length + 1;
  return child.slice(skip).replaceAll("\\", "/");
}

function joinPath(parent, rel) {
  const sep = parent.includes("\\") || /^[A-Za-z]:$/.test(parent) ? "\\" : "/";
  const base = parent.endsWith("/") || parent.endsWith("\\") ? parent : parent + sep;
  return base + rel.replaceAll("/", sep);
}

function ruleForPath(rel) {
  // A name carrying glob metacharacters can only be said exactly with the
  // regex form (rules-v1 has no glob escape).
  return /[*?]/.test(rel)
    ? "re:" + rel.replace(/[.^$|()[\]{}*+?\\]/g, match => "\\" + match)
    : rel;
}

// The service materialises labels the same way at upsert (leaf name,
// fallback "root", numeric-suffix dedupe); mirrored here only so compiled
// exclude rules can speak the label-prefixed coordinates a multi-root set
// saves under. Explicit labels (from an already-saved set) win untouched.
function labelledRoots(paths) {
  const savedLabels = new Map((E?.roots ?? []).map(root => [root.path, root.label]));
  if (paths.length <= 1) return paths.map(path => ({ path, label: savedLabels.get(path) ?? null }));
  const taken = new Set();
  const explicit = paths.filter(path => savedLabels.get(path));
  for (const path of explicit) taken.add(savedLabels.get(path).toLowerCase());
  return paths.map(path => {
    const saved = savedLabels.get(path);
    if (saved) return { path, label: saved };
    const leaf = path.replace(/[/\\]+$/, "").split(/[/\\]/).filter(Boolean).pop() ?? "";
    let base = [...leaf].filter(ch => !"/\\:*?".includes(ch)).join("").trim();
    if (!base || base === "." || base === "..") base = "root";
    base = base.normalize("NFC");
    let candidate = base;
    for (let suffix = 2; taken.has(candidate.toLowerCase()); suffix++) candidate = `${base}-${suffix}`;
    taken.add(candidate.toLowerCase());
    return { path, label: candidate };
  });
}

// A saved exclude that is a plain anchored path (no glob, no regex, has a
// separator) is the tree's own dialect — consume it back into an "off" mark
// so the checkboxes show it. Everything else keeps its exact meaning as a
// hand chip. Multi-root rules shed their label prefix to find their root.
function consumeExcludeAsMark(rule, roots, marks) {
  if (rule.startsWith("re:") || /[*?]/.test(rule) || !rule.includes("/")) return false;
  if (roots.length > 1) {
    const root = roots.find(candidate => candidate.label && rule.startsWith(candidate.label + "/"));
    if (!root) return false;
    marks.set(joinPath(root.path, rule.slice(root.label.length + 1)), "off");
    return true;
  }
  if (roots.length === 1) {
    marks.set(joinPath(roots[0].path, rule), "off");
    return true;
  }
  return false;
}

function effectiveState(path) {
  let best = null;
  for (const [key, state] of E.marks) {
    if (key === path || isUnder(path, key)) {
      if (!best || key.length > best.key.length) best = { key, state };
    }
  }
  return best?.state ?? "off";
}

// marks + loaded listings -> { roots, excludeRules, warnings }. Pure of the
// DOM, so the summary, the live preview and the save all agree by
// construction. The exclude-wins wall: a re-checked node under an unchecked
// parent cannot compile as exclude-parent + include-child (rules-v1 has no
// negation), so the parent's OTHER children become the excludes — and new
// arrivals under that parent will be captured, which the warning says.
function compileMarks() {
  const marks = [...E.marks.entries()].map(([path, state]) => ({ path, state }));
  const on = marks.filter(mark => mark.state === "on");
  const warnings = [];

  const rootPaths = on
    .filter(mark => !on.some(other => other.path !== mark.path && isUnder(mark.path, other.path)))
    .map(mark => mark.path)
    .sort();
  const roots = labelledRoots(rootPaths);

  const subjectFor = (root, rel) =>
    ruleForPath(roots.length > 1 ? root.label + "/" + rel : rel);

  const nearestMarked = path => {
    let best = null;
    for (const mark of marks) {
      if (mark.path !== path && isUnder(path, mark.path)) {
        if (!best || mark.path.length > best.path.length) best = mark;
      }
    }
    return best;
  };

  const excludeRules = [];
  for (const mark of marks) {
    if (mark.state !== "off") continue;
    const near = nearestMarked(mark.path);
    if (near?.state !== "on") continue; // off outside any selection needs no rule
    const root = roots.find(candidate => isUnder(mark.path, candidate.path));
    if (!root) continue;

    const reChecked = on.filter(other =>
      isUnder(other.path, mark.path)
      && nearestMarked(other.path)?.path === mark.path);
    if (reChecked.length === 0) {
      excludeRules.push(subjectFor(root, relOf(mark.path, root.path)));
      continue;
    }

    // The wall: enumerate the unchecked parent's other children as
    // excludes, recursing along the paths that lead to what was re-checked.
    let complete = true;
    const walk = dir => {
      const listing = E.tree.get(dir)?.listing;
      if (!listing) { complete = false; return; }
      const children = [
        ...listing.folders.map(folder => folder.path),
        ...(listing.files ?? []).map(file => joinPath(dir, file.name)),
      ];
      for (const child of children) {
        if (reChecked.some(keep => keep.path === child)) continue;
        if (reChecked.some(keep => isUnder(keep.path, child))) { walk(child); continue; }
        excludeRules.push(subjectFor(root, relOf(child, root.path)));
      }
    };
    walk(mark.path);
    const rel = relOf(mark.path, root.path);
    warnings.push(complete ? word("Selection_Kept", rel) : word("Selection_KeptPartly", rel));
  }

  return { roots, excludeRules, warnings };
}

async function loadTreeDir(fullPath) {
  if (E.tree.has(fullPath)) return E.tree.get(fullPath);
  const listing = await run(
    { command: "browse_folders", path: fullPath || null, includeFiles: true }, { errToast: word("Toast_ListingRefused") });
  const node = { open: true, listing: listing?.result === "folder_listing" ? listing : null };
  E.tree.set(fullPath, node);
  return node;
}

// Best-effort: open the tree down to every mark, so a reopened editor shows
// its selection instead of a collapsed machine.
async function expandToMarks() {
  if (!E) return;
  const chains = new Set([""]);
  for (const [path, state] of E.marks) {
    const sep = path.includes("\\") ? "\\" : "/";
    const parts = path.split(sep).filter(Boolean);
    let current = sep === "/" ? "/" : parts.shift() + "\\";
    chains.add(current);
    const stop = state === "on" ? parts.length : parts.length - 1; // an off mark may be a file
    for (let index = 0; index < stop; index++) {
      current = joinPath(current, parts[index]);
      chains.add(current);
    }
  }
  for (const path of chains) {
    if (!E) return; // the dialog closed mid-expansion
    const node = await loadTreeDir(path);
    node.open = true;
  }
  renderTree();
  renderSelectionSummary();
}

function renderTree() {
  const host = document.getElementById("sel-tree");
  if (!host || !E) return;
  // A folder ticked draws the tree again, and its box keeps the focus it had
  // (WCAG 3.2.2, ADR-0036 Amendment 28).
  keepPlace("sel-tree", () => { host.innerHTML = `<div class="tree-inner">${renderTreeDir("", 0)}</div>`; });

  // Tri-state is a property, not an attribute — painted after the fact.
  for (const box of host.querySelectorAll("input[data-mark-path]")) {
    const path = box.dataset.markPath;
    const state = effectiveState(path);
    box.indeterminate = [...E.marks].some(([key, mark]) => isUnder(key, path) && mark !== state);
  }
}

// A folder's open-or-closed toggle, shared by the selection tree and the
// restore wizard's: a triangle large enough to hit that turns down when the
// folder is open, and says which to a screen reader.
const TWIST_ICON = `<svg viewBox="0 0 16 16" aria-hidden="true" focusable="false"><path d="M5 2.5 12.5 8 5 13.5z"/></svg>`;

// Drawn where nothing else is said from the words, the toggle says its
// language itself (ADR-0237 Amendment 6): the caller passes the mark.
function twistHtml(action, path, name, open, mark = "") {
  return `<button type="button" class="twist"${mark} data-action="${action}" data-path="${esc(path)}"
    aria-expanded="${open}" aria-label="${esc(open ? word("Tree_Collapse", name) : word("Tree_Expand", name))}">${TWIST_ICON}</button>`;
}

function renderTreeDir(fullPath, depth) {
  const node = E.tree.get(fullPath);
  if (!node) {
    loadTreeDir(fullPath).then(() => { renderTree(); renderSelectionSummary(); });
    return `<p class="subtle">${esc(word("Tree_Loading"))}</p>`;
  }

  if (!node.listing) return `<p class="subtle">${"<span class='indent'></span>".repeat(depth)}${esc(word("Tree_WouldNotList"))}</p>`;

  const rows = [];
  for (const folder of node.listing.folders) {
    const state = effectiveState(folder.path);
    const excludedHere = E.marks.get(folder.path) === "off" && state === "off";
    const child = E.tree.get(folder.path);

    // A shade lighter only when nothing in it is captured: a folder with a
    // ticked child is part of the set.
    rows.push(`
      <div class="tree-row ${state === "off" && !capturedWithin(folder.path) ? "off" : ""}">
        ${"<span class='indent'></span>".repeat(depth)}
        ${twistHtml("sel-open", folder.path, folder.name, Boolean(child?.open))}
        <input type="checkbox" class="mark" data-mark-path="${esc(folder.path)}" ${state === "on" ? "checked" : ""}
               aria-label="${esc(word("Tree_Capture", folder.name))}">
        <span class="kind-ico">${said("📁", word("Tree_Folder"))}</span>
        <span class="tree-name">${esc(folder.name)}</span>
        ${excludedHere && nearestOnAbove(folder.path) ? `<span class="badge warn">${esc(word("Tree_Excluded"))}</span>` : ""}
      </div>
      ${child?.open ? renderTreeDir(folder.path, depth + 1) : ""}`);
  }

  for (const file of node.listing.files ?? []) {
    const path = joinPath(node.listing.path, file.name);
    const state = effectiveState(path);
    rows.push(`
      <div class="tree-row ${state === "off" ? "off" : ""}">
        ${"<span class='indent'></span>".repeat(depth)}
        <span class="twist"></span>
        <input type="checkbox" class="mark" data-mark-path="${esc(path)}" ${state === "on" ? "checked" : ""}
               aria-label="${esc(word("Tree_Capture", file.name))}">
        <span class="kind-ico">${said("📄", word("Tree_File"))}</span>
        <span class="tree-name">${esc(file.name)}</span>
        <span class="detail">${fmtBytes(file.length)}</span>
        ${E.marks.get(path) === "off" && nearestOnAbove(path) ? `<span class="badge warn">${esc(word("Tree_Excluded"))}</span>` : ""}
      </div>`);
  }

  return rows.join("") || `<p class="subtle">${"<span class='indent'></span>".repeat(depth)}${esc(word("Tree_Empty"))}</p>`;
}

function nearestOnAbove(path) {
  return [...E.marks].some(([key, state]) => state === "on" && isUnder(path, key));
}

// Whether anything inside the folder at path is ticked.
function capturedWithin(path) {
  return [...E.marks].some(([key, state]) => state === "on" && isUnder(key, path));
}

function toggleMark(path) {
  const target = effectiveState(path) === "on" ? "off" : "on";
  // A fresh decision about a subtree supersedes every finer one inside it.
  for (const key of [...E.marks.keys()]) {
    if (isUnder(key, path)) E.marks.delete(key);
  }
  E.marks.delete(path);
  if (effectiveState(path) !== target) E.marks.set(path, target);
  renderTree();
  renderSelectionSummary();
  validateDraftSoon();
  scheduleLivePreview();
}

function renderSelectionSummary() {
  const host = document.getElementById("sel-summary");
  if (!host || !E) return;
  const { roots, excludeRules, warnings } = compileMarks();
  if (roots.length === 0) {
    say(host, esc(word("Selection_Nothing")));
    return;
  }
  const named = roots.map(root => root.label ?? root.path.replace(/[/\\]+$/, "").split(/[/\\]/).pop() ?? root.path);
  const parts = [
    countedHtml(roots.length, "Selection_Folders", `<b>${roots.length}</b>`, fmtList(named.map(esc))),
  ];
  if (excludeRules.length) parts.push(countedHtml(excludeRules.length, "Selection_Exclusions", `<b>${excludeRules.length}</b>`));
  const rules = E.handExcludes.length + E.handIncludes.length;
  if (rules) parts.push(esc(counted(rules, "Selection_Rules", rules)));
  say(host, parts.join(" · ")
    + (warnings.length ? `<ul class="warnings">${warnings.map(text => `<li>${esc(text)}</li>`).join("")}</ul>` : ""));
}

// The authoritative feedback: a debounced dry walk over the service,
// classifying the draft selection against the set's last backup — or, for a
// brand-new set, against nothing (contract 1.10's draft mode). Skipped when
// the compiled output has not changed since the last walk.
let livePreviewTimer = null;

// One in-flight source walk at a time. A preview superseded by a newer edit,
// a save, or the dialog closing is aborted — and because the console opens a
// service connection per relayed request, the abort reaches the service as a
// hang-up that cancels the walk itself, not just this page's fetch. Without
// it, every settled edit of a large set stacked another multi-minute scan
// behind the reader lane (583916 ms and friends in the 2026-08-25 log).
let sourceScan = null;
function beginSourceScan() {
  sourceScan?.abort();
  sourceScan = new AbortController();
  return sourceScan.signal;
}

function endSourceScans() {
  sourceScan?.abort();
  sourceScan = null;
}

function scheduleLivePreview() {
  clearTimeout(livePreviewTimer);
  livePreviewTimer = setTimeout(async () => {
    if (!E) return;
    const { roots, excludeRules } = compileMarks();
    const host = document.getElementById("change-preview");
    if (!host || roots.length === 0) return;

    const includeRules = [...E.handIncludes];
    const allExcludes = [...excludeRules, ...E.handExcludes];
    const key = JSON.stringify([roots, includeRules, allExcludes]);
    if (key === E.lastPreviewKey) return;

    const result = await run({
      command: "preview_set_changes",
      setName: E.isNew ? (document.getElementById("set-name")?.value.trim() || E.name || "(draft)") : E.name,
      roots: roots.map(root => ({ path: root.path, label: root.label })),
      includeRules,
      excludeRules: allExcludes,
    }, { signal: beginSourceScan() });
    if (!E || !document.getElementById("change-preview")) return;
    if (result?.result !== "set_change_preview") return;
    E.lastPreviewKey = key;
    const report = comparisonReport(result);
    say(document.getElementById("change-preview"),
      `<p class="subtle">${esc(report.summary)}</p>`
      + (report.detail ? `<pre class="report">${esc(report.detail)}</pre>` : ""));
  }, 1200);
}

// What a rule takes, said beside the field rather than only in its
// placeholder, which goes at the first key (WCAG 3.3.2, ADR-0036 Amendment 53).
function ruleFormHtml(list) {
  const example = list === "include" ? word("Rule_IncludeExample", "Projects", "*.docx", "Projects/**")
    : word("Rule_ExcludeExample", "node_modules", "*.iso");
  return `<p class="subtle" id="rule-form">${esc(example)}</p>`;
}

// One list's rule editor, for a wizard step that holds that list alone: the
// include rules are the sources step's selection filters, the exclude rules
// the exclusions step. The summary's Exclusions dialog keeps both lists
// behind one input and a chooser. The sources step labels the include field
// where it can be seen and the exclusions step's is labelled here; a name of
// its own would hide the words a person sees.
function ruleEditorHtml(list) {
  const include = list === "include";
  return `
    ${include ? "" : `<label class="field" for="rule-new">${esc(word("Rule_NewExclusion"))}</label>`}
    ${ruleFormHtml(list)}
    <div class="field-row">
      <input type="text" id="rule-new" class="mono" spellcheck="false" data-list="${list}" aria-describedby="rule-form"
        placeholder="${esc(include ? word("Rule_Placeholder", "*.docx", "Projects/**") : word("Rule_Placeholder", "*.iso", "node_modules"))}">
      <button type="button" class="btn small" data-action="rule-add-raw">${esc(include ? word("Rule_AddFilter") : word("Rule_AddExclusion"))}</button>
    </div>
    <div id="rule-chips" data-list="${list}"></div>`;
}

function renderRuleChips() {
  const host = document.getElementById("rule-chips");
  if (!host || !E) return;
  const only = host.dataset.list; // a wizard step shows its own list alone
  const chip = (rule, list) => `
    <span class="chip removable ${list === "exclude" ? "warn" : "accent"}">
      ${list === "exclude" ? said("−", word("Rule_Exclude")) : said("＋", word("Rule_Include"))} ${esc(rule)}
      <button type="button" class="chip-x" data-action="rule-remove" data-rule="${esc(rule)}" data-list="${list}" aria-label="${esc(word("Rule_Remove"))}">×</button>
    </span>`;
  const empty = only === "include" ? word("Rule_NoFilters")
    : only === "exclude" ? word("Rule_NoExclusions")
    : word("Rule_None");
  host.innerHTML =
    (only === "exclude" ? "" : E.handIncludes.map(rule => chip(rule, "include")).join(""))
    + (only === "include" ? "" : E.handExcludes.map(rule => chip(rule, "exclude")).join(""))
    || `<span class="subtle">${esc(empty)}</span>`;
}

let draftTimer = null;
function validateDraftSoon() {
  clearTimeout(draftTimer);
  draftTimer = setTimeout(validateDraftNow, 350);
}

// One validate_set_draft round trip, its answer painted where the open
// dialog shows defects and the schedule's next runs. Resolves to the answer,
// or null when there is none. Only the newest question paints, and only
// into the dialog it was asked from: an answer outrun by a later edit, or
// arriving after the wizard moved on a step, would show what is no longer
// so.
let draftQuestion = 0;
async function validateDraftNow() {
  clearTimeout(draftTimer);
  if (!E) return null;
  const asked = ++draftQuestion;
  const defects = document.getElementById("draft-defects");
  const preview = document.getElementById("sched-preview");
  const schedule = scheduleFromEditor();
  const compiled = compileMarks();
  const result = await run({
    command: "validate_set_draft",
    schedule,
    includeRules: [...E.handIncludes],
    excludeRules: [...compiled.excludeRules, ...E.handExcludes],

    // Roots and destinations together let the service answer where this
    // set would actually be durable (FR-SNP-007). Sent only once both
    // exist: an editor mid-way through choosing folders should not be
    // told its set survives nothing.
    roots: compiled.roots.map(root => root.path),
    destinations: [...E.destinations],

    // The set the draft is of, new or saved, so the placement condition
    // (ADR-0051) is judged as this very set's save will judge it.
    setId: E.id,

    // What the save would send of the full walk, so a full walk that does
    // not read is named here rather than by the save (ADR-0189).
    fullWalk: fullWalkFromEditor(),

    // What the tick shows, so the answer says what it would give each root
    // (ADR-0072 Amendment 8); unticked, the snapshot helper is not asked.
    captureThroughVolumeSnapshot: volumeSnapshotFromEditor(),
  });
  if (result?.result !== "set_draft_validation" || !E) return null;
  if (asked !== draftQuestion) return result;

  if (defects?.isConnected) {
    // Defects and warnings are shown together but never merged: a defect
    // refuses the save, a warning is a thing worth knowing before the
    // first backup rather than after it.
    say(defects, (result.defects.length || result.warnings?.length)
      ? `<ul class="warnings">`
          + result.defects.map(defect => `<li><b>${esc(word("Draft_ToFix"))}</b> ${esc(defect)}</li>`).join("")
          + (result.warnings ?? []).map(warning => `<li class="advisory"><b>${esc(word("Draft_WorthKnowing"))}</b> ${esc(warning)}</li>`).join("")
          + `</ul>`
      : "");
  }
  paintVolumeReport(result.rootVolumes);
  if (preview?.isConnected) {
    say(preview, esc(!schedule
      ? word("Draft_Manual")
      : result.nextRuns.length
        ? word("Draft_NextRuns", result.nextRuns.map(when => fmtWhen(Date.parse(when))).join("  ·  "))
        : ""));
  }
  return result;
}

function scheduleFromEditor() {
  // Outside the schedule dialog there are no radios to read — the staged
  // draft is the answer, not a phantom "manual".
  if (!document.querySelector("input[name=sched-mode]")) return E?.schedule ?? null;
  const mode = document.querySelector("input[name=sched-mode]:checked")?.value ?? "manual";
  if (mode === "manual") return null;
  if (mode === "every") {
    const n = document.getElementById("sched-n").value.trim() || "0";
    const unit = document.getElementById("sched-unit").value;
    return `every ${n}${unit}`;
  }
  if (mode === "daily") return `daily at ${document.getElementById("sched-time").value || "00:00"}`;
  return E?.schedule ?? null; // custom: whatever the set already had
}

function volumeSnapshotFromEditor() {
  // As the schedule's: outside the dialog that shows the tick, the staged
  // draft is the answer.
  const tick = document.getElementById("set-capture-volume-snapshot");
  return tick ? tick.checked : (E?.captureThroughVolumeSnapshot ?? false);
}

// Each kind of volume snapshot a volume can offer, as a person reads it.
const VOLUME_SNAPSHOT_KINDS = {
  vss: word("Volume_Vss"), apfs: word("Volume_Apfs"), btrfs: word("Volume_Btrfs"),
  zfs: word("Volume_Zfs"), lvm: word("Volume_Lvm"),
};

// One root as the service reports it beside the tick (contract 1.114): the
// root, its volume's filesystem and mount point, what that volume offers,
// and what the setting would give it — through a volume snapshot, or live
// in the service's words, which say why. Unticked, a volume that offers one
// is said to and no more; one that offers none says why, ticked or not.
function rootVolumeLine(volume) {
  const outcome = volume.throughVolumeSnapshot === true
    ? word("Volume_Through")
    : volume.liveBecause;
  if (!volume.mountPoint) return word("Volume_Unmounted", volume.root, outcome ?? word("Volume_Unidentified"));
  const offers = volume.offers
    ? word("Volume_Offers", VOLUME_SNAPSHOT_KINDS[volume.offers] ?? word("Volume_Other", volume.offers))
    : word("Volume_OffersNone");
  return outcome
    ? word("Volume_LineOutcome", volume.root, volume.fileSystem, volume.mountPoint, offers, outcome)
    : word("Volume_Line", volume.root, volume.fileSystem, volume.mountPoint, offers);
}

// The report beside the tick, one line per root, where the open dialog has
// the tick. A root a ticked draft would read live is marked so. A service
// older than 1.114 reports nothing, and nothing is shown.
function paintVolumeReport(rootVolumes) {
  const host = document.getElementById("volume-report");
  if (!host?.isConnected) return;
  say(host, (rootVolumes ?? []).map(volume => {
    const live = volume.throughVolumeSnapshot === false;
    return `<p class="subtle" data-root-volume${live ? " data-live" : ""}>${esc(rootVolumeLine(volume))}</p>`;
  }).join(""));
}

function fullWalkFromEditor() {
  // As the schedule's: outside its dialog the staged draft is the answer.
  if (!document.querySelector("input[name=fw-mode]")) return E?.fullWalk ?? null;
  const mode = document.querySelector("input[name=fw-mode]:checked")?.value ?? "custom";
  if (mode === "default") return null;
  if (mode === "every") {
    const n = document.getElementById("fw-n").value.trim() || "0";
    return `every ${n}${document.getElementById("fw-unit").value}`;
  }
  if (mode === "daily") return `daily at ${document.getElementById("fw-time").value || "00:00"}`;
  return E?.fullWalk ?? null; // custom: whatever the set already had
}

function readPolicyInputs(read) {
  const value = id => {
    const raw = read(id);
    if (raw === undefined || raw === null || String(raw).trim() === "") return null;
    const parsed = Number(String(raw).trim());
    return Number.isInteger(parsed) ? parsed : NaN;
  };
  return {
    keepDaily: value("daily"), keepWeekly: value("weekly"), keepMonthly: value("monthly"),
    minGenerations: value("min"), deferralDays: value("defer"),
    keepDeletedDays: value("deleted") ?? emptyPolicyField("keepDeletedDays"),
  };
}

// What an emptied policy field sends. Absent is "no rule" for every rule but
// the deleted-file duration (contract 1.62), whose absence keeps what stands
// for clients that cannot see it; for that one, an emptied field says zero.
function emptyPolicyField(field) {
  return field === "keepDeletedDays" ? 0 : null;
}

/* ----- adopting a discovered archive (ADR-0061) ----- */
//
// Two phases on one endpoint (FR-DR-009): the first answers what the archive
// recorded and adopts nothing; only the confirming action sends that
// answer's confirmation, with the folders as the person left or re-pointed
// them. The passphrase is re-derived by each phase in the console process,
// so it is held in A between them — and closeDialog() drops it, as it does
// the restore wizard's.

let A = null;

// One call to the ceremony's endpoint: its answer, or null once a toast has
// said everything there is to say.
async function postAdoption(request) {
  let response;
  try {
    response = await fetch("/api/adopt-archive", {
      method: "POST",
      headers: { "Content-Type": "application/json", "Authorization": "Bearer " + token },
      body: JSON.stringify(request),
    });
  } catch {
    toast("warn", word("Confirming_NotAnswering"), { words: true });
    return null;
  }
  const body = await safeJson(response);
  if (!response.ok) { ceremonyRefused(body?.message); return null; }
  return body;
}

// The warning a passphrase set for good carries, alike in each ceremony that sets one.
function ceremonyWarning() {
  return wordHtml("Ceremony_NeverChanges", `<b>${esc(word("Ceremony_Lost"))}</b>`);
}

// A ceremony's refusal is the console process's words where it gives them,
// and the page's own, marked, where it gives none.
function ceremonyRefused(said) {
  if (said) toast("bad", said);
  else toast("bad", word("Ceremony_Refused"), { words: true });
}

function renderAdoptionPreview() {
  const preview = A.preview;
  const name = A.setName || preview.setName || "";
  const archive = `<span class="mono">${esc(preview.repositoryId.slice(0, 12))}…</span>`;
  const lead = A.setName && preview.setName && A.setName !== preview.setName
    ? wordHtml("Adopt_LeadRenamed", archive, esc(preview.setName), esc(A.setName)) : wordHtml("Adopt_Lead", archive);
  const roots = (preview.roots ?? []).map((root, index) => `
    <tr>
      <td>${esc(root.label ?? "")}</td>
      <td><input type="text" id="adopt-root-${index}" value="${esc(root.recordedPath)}" autocomplete="off" spellcheck="false"
          aria-label="${esc(word("Adopt_PathOf", root.recordedPath))}">
        <div class="detail">${wordHtml("Adopt_RecordedAs", `<span class="mono">${esc(root.recordedPath)}</span>`)}</div></td>
      <td>${root.resolves ? `<span class="badge ok">${esc(word("Adopt_Here"))}</span>` : `<span class="badge bad">${esc(word("Adopt_NotHere"))}</span>`}</td>
    </tr>`).join("");
  const count = preview.snapshotCount;
  const label = {
    schedule: word("Adopt_Schedule"), include: word("Adopt_Include"), exclude: word("Adopt_Exclude"),
    retention: word("Adopt_Retention"), history: word("Adopt_History"),
  };
  const shape = [
    [label.schedule, describeSchedule(preview.schedule)],
    ...(preview.includeRules ?? []).map(rule => [label.include, rule]),
    ...(preview.excludeRules ?? []).map(rule => [label.exclude, rule]),
    [label.retention, retentionProse(preview.retention)],
    [label.history, preview.newestSnapshotAt
      ? counted(count, "Adopt_SnapshotsNewest", count, new Date(Number(preview.newestSnapshotAt)).toLocaleString())
      : counted(count, "Adopt_Snapshots", count)],
  ];
  // The values start in one column, past the longest label and two spaces.
  const width = Math.max(...Object.values(label).map(said => said.length)) + 2;
  openDialog(`
    <div id="adopt-preview"${inWords()}>
    <h3>${esc(word("Adopt_Title", name, preview.destinationName))}</h3>
    <p class="dlg-sub">${lead}</p>
    ${roots ? `<table class="table"><thead><tr><th>${esc(word("Adopt_ColumnFolder"))}</th><th>${esc(word("Adopt_ColumnPath"))}</th><th aria-label="${esc(word("Adopt_ColumnActions"))}"></th></tr></thead><tbody>${roots}</tbody></table>`
            : `<p class="detail">${esc(word("Adopt_NoFolders"))}</p>`}
    <pre class="report">${esc(shape.map(([said, value]) => said.padEnd(width) + value).join("\n"))}</pre>
    <pre class="report">${esc((preview.lines ?? []).join("\n"))}</pre>
    <div class="dlg-actions">
      <button type="button" class="btn" data-action="close-dialog">${esc(word("Adopt_Cancel"))}</button>
      <button type="button" class="btn primary" data-action="dest-adopt-confirm">${esc(word("Adopt_Confirm"))}</button>
    </div>
    </div>`);
}

/* ----- configuration actions ----- */

Object.assign(actions, {
  "cfg-add-set"() { openSetEditor(null); },

  "cfg-edit-set"(el) {
    const set = S.sets.find(candidate => candidate.name === el.dataset.name);
    if (set) openSetEditor(set);
  },

  async "sel-open"(el) {
    const node = E.tree.get(el.dataset.path);
    if (node) node.open = !node.open;
    else await loadTreeDir(el.dataset.path);
    renderTree();
    renderSelectionSummary(); // a fresh listing can complete a wall's siblings
  },

  "rule-remove"(el) {
    const list = el.dataset.list === "exclude" ? "handExcludes" : "handIncludes";
    E[list] = E[list].filter(rule => rule !== el.dataset.rule);
    renderRuleChips(); renderSelectionSummary(); validateDraftSoon(); scheduleLivePreview();
  },

  "rule-add-raw"() {
    const input = document.getElementById("rule-new");
    const rule = input.value.trim();
    if (!rule) return;
    // The summary's dialog asks which list; a wizard step's editor is one.
    const which = document.getElementById("rule-list")?.value ?? input.dataset.list;
    const list = which === "exclude" ? "handExcludes" : "handIncludes";
    if (!E[list].includes(rule)) E[list] = [...E[list], rule];
    input.value = "";
    renderRuleChips(); renderSelectionSummary(); validateDraftSoon(); scheduleLivePreview();
  },

  async "picker-browse"(el) {
    const path = document.getElementById(el.dataset.input)?.value.trim() || null;
    await renderFolderPicker(el.dataset.browser, el.dataset.input, path);
  },

  async "picker-to"(el) {
    const host = document.getElementById(el.dataset.browser);
    const leaving = host?.dataset.path;
    const up = !!el.closest(".picker-head");
    await renderFolderPicker(el.dataset.browser, el.dataset.input, el.dataset.path || null);
    // The listing drawn over took the control that had focus with it; focus
    // goes on where the person now is in the tree (ADR-0036 Amendment 34).
    // Focus the person has since put elsewhere is left there.
    if (!host || host.hidden || (document.activeElement && document.activeElement !== document.body)) return;
    const folders = [...host.querySelectorAll(".picker-row [data-action='picker-to']")];
    const target = (up ? folders.find(folder => folder.dataset.path === leaving) : null) ?? folders[0] ?? focusables(host)[0];
    target?.focus();
  },

  "picker-choose"(el) {
    const input = document.getElementById(el.dataset.input);
    if (input) input.value = el.dataset.path;
    const browse = shutFolderPicker(el.dataset.browser);
    (input ?? browse)?.focus();
  },

  async "preview-changes"(el) {
    const host = document.getElementById("change-preview");
    if (!host) return;
    const { roots, excludeRules } = compileMarks();
    if (roots.length === 0) { toast("warn", word("Toast_TickFolder"), { words: true }); return; }

    await withBusy(el, async () => {
      say(host, `<p class="subtle">${esc(word("Editor_Walking"))}</p>`);
      const result = await run({
        command: "preview_set_changes",
        setName: E.isNew ? (E.name || "(draft)") : E.name,
        roots: roots.map(root => ({ path: root.path, label: root.label })),
        includeRules: [...E.handIncludes],
        excludeRules: [...excludeRules, ...E.handExcludes],
      }, { errToast: word("Toast_CouldNotCompare"), signal: beginSourceScan() });
      if (!result || result.result !== "set_change_preview") { say(host, ""); return; }

      E.lastPreviewKey = JSON.stringify([roots, [...E.handIncludes], [...excludeRules, ...E.handExcludes]]);
      const report = comparisonReport(result);
      say(host, `
        <p class="subtle">${esc(report.summary)}</p>
        ${report.detail ? `<pre class="report">${esc(report.detail)}</pre>` : ""}`);
    });
  },

  "sec-name"(el) { openSetSection("name", el); },
  "sec-schedule"(el) { openSetSection("schedule", el); },
  "sec-locations"(el) { openSetSection("locations", el); },
  "sec-exclusions"(el) { openSetSection("exclusions", el); },
  "sec-destinations"(el) { openSetSection("destinations", el); },
  "sec-retention"(el) { openSetSection("retention", el); },
  "sec-other"(el) { openSetSection("other", el); },

  // A section's Save stages its values into the draft and returns to the
  // summary — the service hears nothing until the one confirm below.
  "sec-save"() {
    const section = document.getElementById("set-editor")?.dataset.section;
    if (!stageSection(section)) return;
    E.touched.add(section);
    E.sectionSnapshot = null;
    giveWayTo(E.opener);
    renderSetSummary();
  },

  // A wizard step's Next stages it, then holds while the service names a
  // defect in the draft as it now stands.
  async "wiz-next"(el) {
    await withBusy(el, async () => {
      const at = E.step;
      if (!stageSection(NEW_SET_STEPS[at].key)) return;
      if (!(await wizardStepClear())) return;
      if (!E || E.step !== at) return; // closed, or moved on, while the service answered
      E.step = at + 1;
      E.reached = Math.max(E.reached, E.step);
      renderSetWizard();
    });
  },

  // Back and the step indicator keep what the step holds, answered or not.
  "wiz-back"() {
    if (!stageSection(NEW_SET_STEPS[E.step].key, { lenient: true })) return;
    E.step -= 1;
    renderSetWizard();
  },

  "wiz-goto"(el) {
    const target = Number(el.dataset.step);
    if (!Number.isInteger(target) || target > E.reached || target === E.step) return;
    if (!stageSection(NEW_SET_STEPS[E.step].key, { lenient: true })) return;
    E.step = target;
    renderSetWizard();
  },

  // Create is the wizard's one save. A new set has no saved baseline, so
  // there is no material comparison to make; the service queues its first
  // backup the moment it is saved (FR-SVC-015).
  async "wiz-create"(el) {
    await withBusy(el, async () => {
      const at = E.step;
      if (!stageSection(NEW_SET_STEPS[at].key)) return;
      const unanswered = firstUnansweredStep();
      if (unanswered >= 0) {
        toast("warn", word("Toast_StepUnanswered", unanswered + 1, NEW_SET_STEPS[unanswered].label), { words: true });
        E.step = unanswered;
        renderSetWizard();
        return;
      }
      if (!(await wizardStepClear())) return;
      if (!E || E.step !== at) return;
      await applySetUpsert(payloadFromDraft());
    });
  },

  "sec-cancel"() {
    // Live-mutating sections (tree marks, rule chips, destination toggles)
    // are rolled back to the snapshot their dialog opened with.
    if (E.sectionSnapshot) Object.assign(E, E.sectionSnapshot);
    E.sectionSnapshot = null;
    endSourceScans();
    giveWayTo(E.opener);
    renderSetSummary();
  },

  "set-cancel-all"() {
    closeDialog(); // the draft dies with the dialog; nothing was saved
  },

  async "set-confirm-all"(el) {
    if (!E.name) { toast("warn", word("Toast_ConfirmNameNeeded"), { words: true }); return; }
    const payload = payloadFromDraft();
    if (payload.roots.length === 0) {
      toast("warn", word("Toast_ConfirmFolderNeeded", sectionTitle("locations")), { words: true });
      return;
    }

    // A material edit — the roots or the rules — changes what future backups
    // hold: files can silently leave the backup. So it is never applied on
    // one click: step two states the edit and only its explicit Apply saves
    // (ADR-0038). Compared as sorted sets, so mere reordering is not
    // material. Everything else (name, schedule, retention) applies from
    // this confirm directly.
    const saved = E.isNew ? null : S.sets.find(set => set.id === E.id);
    const sortedEqual = (left, right) =>
      JSON.stringify([...left].sort()) === JSON.stringify([...right].sort());
    const material = saved && (
      !sortedEqual(rootsOf(saved), payload.roots.map(root => root.path))
      || !sortedEqual(saved.includeRules ?? [], payload.includeRules)
      || !sortedEqual(saved.excludeRules ?? [], payload.excludeRules));

    if (!material) {
      await withBusy(el, () => applySetUpsert(payload));
      return;
    }

    // The confirm panel opens at once and the comparison — a full walk of
    // the source — fills it in from the background; Apply never waits for
    // it (ADR-0038: the service queues its own rescan either way).
    E.pendingSave = payload;
    E.opener = placeOf(el, dialog);
    renderSetSaveConfirm(saved, null, null, { comparing: true });

    const signal = beginSourceScan();
    let preview = null;
    let previewError = null;
    try {
      const result = await api({
        command: "preview_set_changes",
        setName: saved.name,
        roots: payload.roots,
        includeRules: payload.includeRules,
        excludeRules: payload.excludeRules,
      }, { signal });
      if (result.result === "set_change_preview") preview = result;
      else previewError = result.message ?? word("Confirm_Unexpected");
    } catch (error) {
      if (error.kind === "aborted") return;
      previewError = error.message;
    }

    // Filled in only if the operator is still looking at this very step —
    // not after Back, not after Apply, not in a dialog reopened for
    // something else.
    if (E?.pendingSave === payload && document.getElementById("set-confirm")) {
      renderSetSaveConfirm(saved, preview, previewError);
    }
  },

  "set-save-back"() {
    endSourceScans(); // the walk was informing a step that no longer exists
    document.getElementById("set-confirm")?.remove();
    const beneath = document.getElementById("set-summary") ?? document.getElementById("set-editor");
    if (beneath) beneath.hidden = false;
    E.pendingSave = null;
    giveWayTo(E.opener);
    regainFocus();
  },

  async "set-save-apply"(el) {
    const payload = E.pendingSave;
    if (!payload) return;
    // The advisory walk yields the reader lane before the save queues the
    // authoritative rescan job onto it.
    endSourceScans();
    await withBusy(el, () => applySetUpsert(payload, { material: true }));
  },

  "cfg-delete-set"(el) {
    const name = el.dataset.name;
    openDialog(`<div id="remove-set"${inWords()}>
      <h3>${esc(word("RemoveSet_Title"))}</h3>
      <p class="dlg-sub">${wordHtml("RemoveSet_Lead", `<b>${esc(name)}</b>`)}</p>
      <label class="field" for="confirm-word">${wordHtml("RemoveSet_Type", `<b>${esc(name)}</b>`)}</label>
      <input type="text" id="confirm-word" class="confirm-word" autocomplete="off" spellcheck="false"
             data-action-input="confirm-word" data-word="${esc(name.toLowerCase())}" data-enables="delete-set-go">
      <div class="dlg-actions">
        <button type="button" class="btn" data-action="close-dialog">${esc(word("RemoveSet_Cancel"))}</button>
        <button type="button" class="btn danger" id="delete-set-go" data-action="cfg-delete-set-go" data-name="${esc(name)}" disabled>${
          esc(word("RemoveSet_Go"))}</button>
      </div></div>`);
    document.getElementById("confirm-word").focus();
  },

  async "cfg-delete-set-go"(el) {
    await withBusy(el, async () => {
      const result = await run(
        { command: "delete_backup_set", name: el.dataset.name }, { errToast: word("RemoveSet_Refused") });
      if (result?.result === "configuration_change") {
        reportDialog(word("RemoveSet_Done"), result.lines);
        refreshConfigData(); refreshStatus();
      }
    });
  },

  // The write-only setup ceremony (ADR-0042). The passphrase goes to the
  // CONSOLE PROCESS on this machine, which derives the keys and seals the
  // write bundle to the service; it never crosses the command contract. One
  // dialog serves creation and adoption — the console tells them apart by
  // whether a v2 archive already exists.
  "cfg-write-only"(el) {
    const name = el.dataset.name;
    openDialog(`
      <div id="write-only-confirm"${inWords()}>
      <h3>${esc(word("WriteOnly_Title", name))}</h3>
      <p class="dlg-sub">${wordHtml("WriteOnly_Lead", `<b>${esc(word("WriteOnly_NeverRead"))}</b>`)}</p>
      <label class="field" for="wo-passphrase">${esc(word("Confirming_Passphrase"))}</label>
      <input type="password" id="wo-passphrase" autocomplete="new-password">
      <ul class="warnings"><li>${ceremonyWarning()}</li></ul>
      <label class="check-row"><input type="checkbox" id="wo-ack">
        ${esc(word("Ceremony_Understand"))}</label>
      <div class="dlg-actions">
        <button type="button" class="btn" data-action="close-dialog">${esc(word("Confirming_Cancel"))}</button>
        <button type="button" class="btn danger" data-action="cfg-write-only-go" data-name="${esc(name)}">${esc(word("WriteOnly_Go"))}</button>
      </div>
      </div>`);
    document.getElementById("wo-passphrase").focus();
  },

  async "cfg-write-only-go"(el) {
    const passphrase = document.getElementById("wo-passphrase")?.value ?? "";
    const acknowledged = document.getElementById("wo-ack")?.checked ?? false;
    if (!passphrase) { toast("warn", word("Confirming_EnterPassphrase"), { words: true }); return; }
    if (!acknowledged) { toast("warn", word("WriteOnly_NeedsAck"), { words: true }); return; }
    await withBusy(el, async () => {
      let response;
      try {
        response = await fetch("/api/provision-write-only", {
          method: "POST",
          headers: { "Content-Type": "application/json", "Authorization": "Bearer " + token },
          body: JSON.stringify({ setName: el.dataset.name, passphrase, acknowledged }),
        });
      } catch {
        toast("warn", word("Confirming_NotAnswering"), { words: true });
        return;
      }
      const body = await safeJson(response);
      if (!response.ok) { ceremonyRefused(body?.message); return; }
      if (body?.outcome === "provisioned") {
        reportDialog(word("WriteOnly_Done"), body.lines ?? []);
        refreshConfigData(); refreshStatus();
      } else {
        ceremonyRefused(body?.detail);
      }
    });
  },

  // Adopting a destination's archives (ADR-0061): after a rebuild, point
  // the product at the drive its backups are on, see what is there, and
  // take a set back under its original ids. Discovery is credential-free;
  // adoption is the write-only ceremony above, derived in the console
  // process against the DISCOVERED archive's salt — the passphrase never
  // crosses the command contract.
  async "dest-discover"(el) {
    const name = el.dataset.name;
    await withBusy(el, async () => {
      const result = await run(
        { command: "discover_archives", destinationName: name }, { errToast: word("Discover_Refused") });
      if (!result || result.result !== "archives_discovered") return;
      const rows = (result.archives ?? []).map(archive => `
        <tr>
          <td class="mono detail">${esc(archive.repositoryId.slice(0, 12))}…</td>
          <td class="detail">${esc(archive.createdBy ?? "")}<br>${archive.createdAt ? esc(new Date(Number(archive.createdAt)).toLocaleString()) : ""}</td>
          <td>${esc(fmtCount(archive.snapshotObjects ?? 0))}</td>
          <td>${esc(archive.ownedBySet ? word("Discover_OwnedBySet", archive.ownedBySet)
            : archive.sameInstallation ? word("Discover_ThisInstallation") : word("Discover_Nobody"))}</td>
          <td>${archive.ownedBySet ? "" : `<button type="button" class="btn small" data-action="dest-adopt" data-name="${esc(name)}" data-repo="${esc(archive.repositoryId)}">${esc(word("Discover_Adopt"))}</button>`}</td>
        </tr>`).join("");
      const warnings = (result.warnings ?? []).map(line => `<li>${esc(line)}</li>`).join("");
      openDialog(`
        <div id="discovery"${inWords()}>
        <h3>${esc(word("Discover_Title", name))}</h3>
        <p class="dlg-sub">${esc(word("Discover_Lead"))}</p>
        ${rows ? `<table class="table"><thead><tr><th>${esc(word("Discover_Archive"))}</th><th>${esc(word("Discover_WrittenBy"))}</th><th>${esc(word("Discover_Snapshots"))}</th><th>${esc(word("Discover_OwnedBy"))}</th><th aria-label="${esc(word("Discover_Actions"))}"></th></tr></thead><tbody>${rows}</tbody></table>`
               : `<p class="detail">${esc(word("Discover_None"))}</p>`}
        ${warnings ? `<ul class="warnings">${warnings}</ul>` : ""}
        <div class="dlg-actions"><button type="button" class="btn" data-action="close-dialog">${esc(word("Discover_Close"))}</button></div>
        </div>`);
    });
  },

  "dest-adopt"(el) {
    const name = el.dataset.name;
    const repo = el.dataset.repo;
    openDialog(`
      <div id="adopt-ask"${inWords()}>
      <h3>${esc(word("AdoptAsk_Title", name))}</h3>
      <p class="dlg-sub">${wordHtml("AdoptAsk_Lead", `<span class="mono">${esc(repo.slice(0, 12))}…</span>`)}</p>
      <label class="field" for="adopt-passphrase">${esc(word("Confirming_Passphrase"))}</label>
      <input type="password" id="adopt-passphrase" autocomplete="current-password">
      <label class="field" for="adopt-name">${esc(word("AdoptAsk_SetName"))} <span class="detail">${esc(word("AdoptAsk_SetNameHint"))}</span></label>
      <input type="text" id="adopt-name" autocomplete="off" spellcheck="false">
      <ul class="warnings"><li>${ceremonyWarning()}</li></ul>
      <label class="check-row"><input type="checkbox" id="adopt-ack">
        ${esc(word("Ceremony_Understand"))}</label>
      <div class="dlg-actions">
        <button type="button" class="btn" data-action="close-dialog">${esc(word("Confirming_Cancel"))}</button>
        <button type="button" class="btn primary" data-action="dest-adopt-go" data-name="${esc(name)}" data-repo="${esc(repo)}">${esc(word("AdoptAsk_Go"))}</button>
      </div>
      </div>`);
    document.getElementById("adopt-passphrase").focus();
  },

  async "dest-adopt-go"(el) {
    const passphrase = document.getElementById("adopt-passphrase")?.value ?? "";
    const acknowledged = document.getElementById("adopt-ack")?.checked ?? false;
    const setName = document.getElementById("adopt-name")?.value.trim() ?? "";
    if (!passphrase) { toast("warn", word("Confirming_EnterPassphrase"), { words: true }); return; }
    if (!acknowledged) { toast("warn", word("AdoptAsk_NeedsAck"), { words: true }); return; }
    await withBusy(el, async () => {
      const request = {
        destinationName: el.dataset.name, repositoryId: el.dataset.repo, passphrase, acknowledged,
        setName: setName || null,
      };
      const body = await postAdoption(request);
      if (body?.outcome === "preview") {
        A = { request, setName, preview: body.preview };
        renderAdoptionPreview();
      } else if (body) {
        ceremonyRefused(body.detail);
      }
    });
  },

  async "dest-adopt-confirm"(el) {
    if (!A) return;
    const recorded = A.preview.roots ?? [];
    const paths = recorded.map((_, index) => document.getElementById(`adopt-root-${index}`)?.value.trim() ?? "");
    if (paths.some(path => !path)) { toast("warn", word("AdoptAsk_EveryFolder"), { words: true }); return; }
    const repointed = paths.some((path, index) => path !== recorded[index].recordedPath);
    await withBusy(el, async () => {
      const body = await postAdoption({
        ...A.request,
        confirmation: A.preview.confirmation,
        roots: repointed ? recorded.map((root, index) => ({ path: paths[index], label: root.label })) : null,
      });
      if (body?.outcome === "adopted") {
        A = null;
        const set = body.set ?? {};
        const lines = [...(body.lines ?? [])];
        if ((set.missingRoots ?? []).length) lines.push(word("Adopted_Missing", fmtList(set.missingRoots)));
        reportDialog(word("Adopted_Title", set.setName ?? ""), lines);
        refreshConfigData(); refreshStatus();
      } else if (body) {
        ceremonyRefused(body.detail);
      }
    });
  },

  "dest-add-local"() { openDestEditor("local-path", null); },
  "dest-add-peer"() { openDestEditor("peer", null); },
  "dest-add-s3"() { openDestEditor("s3", null); },
  "dest-add-azure-blob"() { openDestEditor("azure-blob", null); },

  "cfg-edit-dest"(el) {
    const destination = S.destinations.find(candidate => candidate.id === el.dataset.id);
    if (destination) openDestEditor(destination.kind, destination);
  },

  async "svc-settings-save"(el) {
    // Every field goes as shown: an emptied text clears, and an emptied
    // width goes as 0, which clears too. Null would keep the stored value,
    // and make clearing silently do nothing.
    const widthText = document.getElementById("svc-max-backups").value.trim();
    const update = {
      command: "update_service_settings",
      backgroundWindow: document.getElementById("svc-window").value.trim(),
      backgroundReadLimit: document.getElementById("svc-read-limit").value.trim(),
      maxConcurrentBackups: widthText === "" ? 0 : Number(widthText),
      backgroundCpuLimit: document.getElementById("svc-cpu-limit").value.trim(),
      writeBehindRoom: document.getElementById("svc-write-behind-room").value.trim(),
    };
    if (!Number.isInteger(update.maxConcurrentBackups)) {
      toast("warn", word("Settings_PoolWidth"), { words: true }); return;
    }

    await withBusy(el, async () => {
      const result = await run(update, { errToast: word("Settings_Refused") });
      if (result) {
        // What the service says changed is its own; where it says nothing, the page says it saved.
        const lines = (result.lines ?? []).join(" ");
        if (lines) toast("ok", lines);
        else toast("ok", word("Settings_Saved"), { words: true });
        refreshConfigData(); refreshStatus();
      }
    });
  },

  async "dest-save"(el) {
    const kind = el.dataset.kind;
    const s3 = kind === "s3";
    const azure = kind === "azure-blob";
    const drillText = document.getElementById("dest-drill").value.trim();
    const shareText = document.getElementById("dest-proof-share").value;
    const sampleText = document.getElementById("dest-rotation-sample").value;
    const awayText = document.getElementById("dest-offline-days").value;
    const field = id => document.getElementById(id)?.value.trim() ?? "";
    const descriptor = {
      id: el.dataset.id || null,
      name: document.getElementById("dest-name").value.trim(),
      kind,
      path: kind === "local-path" ? document.getElementById("dest-path").value.trim() : null,
      fingerprint: kind === "peer" ? document.getElementById("dest-fp").value.trim() : null,
      // A container's endpoint is optional: none is the account at the
      // public service (ADR-0093).
      endpoint: kind === "peer" || s3 ? document.getElementById("dest-endpoint").value.trim()
        : azure ? field("dest-endpoint") || null : null,
      // An object store's address (ADR-0091, ADR-0093); an emptied optional
      // field goes as empty, which the service reads as none.
      bucket: s3 ? field("dest-bucket") : null,
      region: s3 ? field("dest-region") : null,
      prefix: s3 || azure ? field("dest-prefix") : null,
      addressing: s3 ? field("dest-addressing") : null,
      account: azure ? field("dest-account") : null,
      container: azure ? field("dest-container") : null,
      failureDomain: document.getElementById("dest-domain").value || null,
      deepVerifyIntervalDays: Number(field("dest-sweep")) || null,
      priority: intOrNull(document.getElementById("dest-priority").value),
      // Contract 1.44: both go as shown, so an emptied field clears — the
      // empty limit and the zero cadence are the wire's "remove it".
      transferLimit: document.getElementById("dest-limit").value.trim(),
      drillIntervalDays: drillText === "" ? 0 : Number(drillText),
      // Contract 1.94: the same, an emptied field reading as the zero that
      // returns the share to the default.
      newBackupProofShare: Number(shareText),
      // Contract 1.96: the rotating sample, the same way.
      rotationSample: Number(sampleText),
      // Contract 1.110: the days it may be away before it is warned of.
      offlineWarningDays: Number(awayText),
    };
    if (!descriptor.name) { toast("warn", word("DestToast_NameNeeded"), { words: true }); return; }
    if (!Number.isInteger(descriptor.drillIntervalDays) || descriptor.drillIntervalDays < 0) {
      toast("warn", word("DestToast_DrillNotNumber"), { words: true }); return;
    }
    if (!Number.isInteger(descriptor.newBackupProofShare) || descriptor.newBackupProofShare < 0) {
      toast("warn", word("DestToast_ShareNotNumber"), { words: true }); return;
    }
    if (!Number.isInteger(descriptor.rotationSample) || descriptor.rotationSample < 0) {
      toast("warn", word("DestToast_SampleNotNumber"), { words: true }); return;
    }
    if (!Number.isInteger(descriptor.offlineWarningDays) || descriptor.offlineWarningDays < 0) {
      toast("warn", word("DestToast_AwayNotNumber"), { words: true }); return;
    }
    if (document.getElementById("dest-priority").value.trim() !== "" && descriptor.priority === null) {
      toast("warn", word("Toast_PriorityNotNumber"), { words: true }); return;
    }
    // The secret is read here and sent only to the console's own endpoint,
    // which seals it to the service; nothing typed is sent when nothing was.
    const keyId = s3 ? field("dest-key-id") : "";
    const secret = s3 || azure ? (document.getElementById("dest-secret")?.value ?? "") : "";
    const credentialKind = azure ? document.getElementById("dest-credential-kind").value : "access-key";
    if (s3 && secret && !keyId) { toast("warn", word("DestToast_KeyIdNeeded"), { words: true }); return; }

    await withBusy(el, async () => {
      const result = await run(
        { command: "upsert_destination", destination: descriptor }, { errToast: word("DestToast_Refused") });
      if (!result) return;
      toast("ok", word("DestToast_Saved", descriptor.name), { words: true });
      closeDialog();
      // The service answers with lines only when it has something to say
      // back: a relative path it resolved, or a move onto a root's drive
      // that only a Debug build lets stand (ADR-0051 Amendment 2).
      const lines = result.result === "configuration_change" ? [...(result.lines ?? [])] : [];
      if (secret) {
        const stored = await storeCredential(descriptor.name, credentialKind, keyId, secret);
        if (stored) lines.push(...stored);
      }
      if (lines.length) reportDialog(word("DestReport_Saved", descriptor.name), lines);
      refreshConfigData(); refreshStatus();
    });
  },

  "cfg-delete-dest"(el) {
    const name = el.dataset.name;
    openDialog(`<div id="dest-remove"${inWords()}>
      <h3>${esc(word("DestRemove_Title"))}</h3>
      <p class="dlg-sub">${wordHtml("DestRemove_Lead", `<b>${esc(name)}</b>`)}</p>
      <div class="dlg-actions">
        <button type="button" class="btn" data-action="close-dialog">${esc(word("DestRemove_Cancel"))}</button>
        <button type="button" class="btn danger" data-action="cfg-delete-dest-go" data-name="${esc(name)}">${esc(word("DestRemove_Go"))}</button>
      </div></div>`);
  },

  async "cfg-delete-dest-go"(el) {
    await withBusy(el, async () => {
      const result = await run(
        { command: "delete_destination", name: el.dataset.name }, { errToast: word("DestToast_RemoveRefused") });
      if (result?.result === "configuration_change") {
        reportDialog(word("DestReport_Removed"), result.lines);
        refreshConfigData(); refreshStatus();
      }
    });
  },

  "invite-open"() {
    openDialog(`<div id="invite-editor"${inWords()}>
      <h3>${esc(word("Invite_Title"))}</h3>
      <p class="dlg-sub">${wordHtml("Invite_Lead", `<b>${esc(word("Peer_YourApproval"))}</b>`)}</p>
      <label class="field" for="inv-label">${esc(word("Invite_Label"))}</label>
      <input type="text" id="inv-label" spellcheck="false" placeholder="${esc(word("Invite_LabelExample"))}">
      <div class="field" id="inv-role-said">${esc(word("Invite_Role"))}</div>
      <div class="radio-row" role="radiogroup" aria-labelledby="inv-role-said">
        <label><input type="radio" name="inv-role" value="stores-here" checked> ${esc(word("Invite_RoleHere"))}</label>
        <label><input type="radio" name="inv-role" value="stores-for-us"> ${esc(word("Invite_RoleUs"))}</label>
        <label><input type="radio" name="inv-role" value="both"> ${esc(word("Invite_RoleBoth"))}</label>
      </div>
      <div class="field-row wrap">
        <label class="mini">${esc(word("Invite_Quota"))} <input type="text" id="inv-quota" class="num"></label>
        <label class="mini">${esc(word("Invite_Valid"))} <input type="text" id="inv-ttl" class="num" value="24"></label>
      </div>
      <div class="dlg-actions">
        <button type="button" class="btn" data-action="close-dialog">${esc(word("Peer_Cancel"))}</button>
        <button type="button" class="btn primary" data-action="invite-create">${esc(word("Invite_Issue"))}</button>
      </div></div>`);
    document.getElementById("inv-label").focus();
  },

  async "invite-create"(el) {
    const label = document.getElementById("inv-label").value.trim();
    if (!label) { toast("warn", word("Invite_NameNeeded"), { words: true }); return; }
    const role = document.querySelector("input[name=inv-role]:checked").value;
    const quotaGib = Number(document.getElementById("inv-quota").value.trim() || "0");
    const ttlHours = Number(document.getElementById("inv-ttl").value.trim() || "24");

    await withBusy(el, async () => {
      const result = await run({
        command: "create_pairing_invite",
        label, role,
        quotaBytes: quotaGib > 0 ? Math.round(quotaGib * 1024 * 1024 * 1024) : null,
        timeToLiveMinutes: Math.max(1, Math.round(ttlHours * 60)),
      }, { errToast: word("Invite_Refused") });
      if (result?.result !== "pairing_invite") return;

      openDialog(`<div id="invite-issued"${inWords()}>
        <h3>${esc(word("Invite_IssuedTitle"))}</h3>
        <p class="dlg-sub">${wordHtml("Invite_IssuedLead", `<b>${esc(word("Invite_Once"))}</b>`)}</p>
        <div class="code-display mono" id="invite-code">${esc(result.code)}</div>
        <div class="actions-row">
          <button type="button" class="btn small" data-action="invite-copy">⧉ ${esc(word("Invite_Copy"))}</button>
        </div>
        <p class="dlg-sub">
          ${result.listeningEndpoint ? wordHtml("Invite_PairAgainst", `<b class="mono">${esc(result.listeningEndpoint)}</b>`) : ""}
          ${esc(word("Invite_Expires", fmtWhen(result.expiresAt)))}
        </p>
        ${result.warning ? `<ul class="warnings"><li>${esc(result.warning)}</li></ul>` : ""}
        <div class="dlg-actions"><button type="button" class="btn primary" data-action="close-dialog">${esc(word("Peer_Close"))}</button></div></div>`);
      refreshConfigData();
    });
  },

  async "invite-copy"() {
    try {
      await navigator.clipboard.writeText(document.getElementById("invite-code").textContent.trim());
      toast("ok", word("Invite_Copied"), { words: true });
    } catch {
      toast("warn", word("Invite_NoClipboard"), { words: true });
    }
  },

  // A revoked invite cannot be had back: its code stops working, and pairing
  // later takes a new invite (WCAG 3.3.4, ADR-0036 Amendment 29).
  "invite-revoke"(el) {
    const invite = (S.invites ?? []).find(current => current.inviteId === el.dataset.id);
    const lead = invite ? wordHtml("Invite_RevokeLead", `<b>${esc(invite.label)}</b>`)
      : wordHtml("Invite_RevokeLeadId", `<span class="mono">${esc(el.dataset.id)}</span>`);
    openDialog(`<div id="invite-revoke"${inWords()}>
      <h3>${esc(word("Invite_RevokeTitle"))}</h3>
      <p class="dlg-sub">${lead}</p>
      <div class="dlg-actions">
        <button type="button" class="btn" data-action="close-dialog">${esc(word("Peer_Cancel"))}</button>
        <button type="button" class="btn danger" id="invite-revoke-go" data-action="invite-revoke-go" data-id="${esc(el.dataset.id)}">${esc(word("Invite_RevokeGo"))}</button>
      </div></div>`);
  },

  async "invite-revoke-go"(el) {
    await withBusy(el, async () => {
      const result = await run(
        { command: "revoke_pairing_invite", inviteId: el.dataset.id }, { errToast: word("Invite_RevokeRefused") });
      if (result) {
        closeDialog();
        toast("ok", word("Invite_Revoked"), { words: true });
        refreshConfigData();
      }
    });
  },

  "pair-open"() {
    openDialog(`<div id="pair-editor"${inWords()}>
      <h3>${esc(word("Pair_Title"))}</h3>
      <p class="dlg-sub">${wordHtml("Pair_Lead", `<b>${esc(word("Peer_YourApproval"))}</b>`)}</p>
      <label class="field" for="pair-code">${esc(word("Pair_Code"))} <span class="plain">${esc(word("Pair_CodeNote"))}</span></label>
      <input type="text" id="pair-code" class="mono" spellcheck="false" autocomplete="off" placeholder="xxxx-xxxx-xxxx-xxxx-xxxx-xxxx-xxxx-xxxx-xx">
      <div class="field-row">
        <span class="grow"><label class="field" for="pair-host">${esc(word("Pair_Host"))} <span class="plain">${esc(word("Pair_HostNote"))}</span></label>
        <input type="text" id="pair-host" class="mono" spellcheck="false" placeholder="${esc(word("Pair_HostExample", "203.0.113.7", "vault.example"))}"></span>
        <span><label class="field" for="pair-port">${esc(word("Pair_Port"))}</label>
        <input type="text" id="pair-port" class="num" value=""></span>
      </div>
      <label class="field" for="pair-label">${esc(word("Pair_Label"))}</label>
      <input type="text" id="pair-label" spellcheck="false" placeholder="${esc(word("Pair_LabelExample"))}">
      <div class="dlg-actions">
        <button type="button" class="btn" data-action="close-dialog">${esc(word("Peer_Cancel"))}</button>
        <button type="button" class="btn primary" data-action="pair-go">${esc(word("Pair_Go"))}</button>
      </div></div>`);
    document.getElementById("pair-code").focus();
  },

  async "pair-go"(el) {
    const code = document.getElementById("pair-code").value.trim();
    const host = document.getElementById("pair-host").value.trim();
    const port = Number(document.getElementById("pair-port").value.trim());
    const label = document.getElementById("pair-label").value.trim() || host;
    if (!code || !host || !port) { toast("warn", word("Pair_Needed"), { words: true }); return; }

    await withBusy(el, async () => {
      const result = await run(
        { command: "pair_with_invite", code, host, port, label }, { errToast: word("Pair_Refused") });
      if (result?.result !== "pairing_completed") return;

      const pinned = [`<b>${esc(result.label)}</b>`, `<span class="mono">${esc(result.fingerprint)}</span>`, `<b>${esc(result.theirRole)}</b>`];
      openDialog(`<div id="pair-done"${inWords()}>
        <h3>${ico("✔")} ${esc(word("Pair_DoneTitle"))}</h3>
        <p class="dlg-sub">${result.quotaBytes ? wordHtml("Pair_DoneLeadQuota", ...pinned, esc(fmtBytes(result.quotaBytes)))
          : wordHtml("Pair_DoneLead", ...pinned)}</p>
        <p class="dlg-sub">${esc(word("Pair_DoneNext"))}</p>
        <div class="dlg-actions">
          <button type="button" class="btn" data-action="close-dialog">${esc(word("Peer_Close"))}</button>
          <button type="button" class="btn primary" data-action="pair-add-dest"
                  data-label="${esc(result.label)}" data-fp="${esc(result.fingerprint)}"
                  data-endpoint="${esc(host)}:${port}">${esc(word("Pair_AddDestination"))}</button>
        </div></div>`);
      refreshConfigData();
    });
  },

  "pair-add-dest"(el) {
    openDestEditor("peer", {
      id: null,
      name: el.dataset.label,
      kind: "peer",
      fingerprint: el.dataset.fp,
      endpoint: el.dataset.endpoint,
      path: null, failureDomain: null, deepVerifyIntervalDays: null,
    });
  },
});

/* ----- destination editor & root browser ----- */

// Where a destination is, in one line: a folder, a peer's address and
// fingerprint, a store's endpoint, bucket and prefix, or a container's
// account, name and prefix, behind an endpoint only when one is declared.
function destinationAddress(destination) {
  if (destination.kind === "s3") {
    return `${destination.endpoint ?? ""} · ${destination.bucket ?? ""}${destination.prefix ? "/" + destination.prefix : ""}`;
  }
  if (destination.kind === "azure-blob") {
    return `${destination.endpoint ? destination.endpoint + " · " : ""}${destination.account ?? ""} · `
      + `${destination.container ?? ""}${destination.prefix ? "/" + destination.prefix : ""}`;
  }
  return destination.path
    ?? (destination.endpoint ? destination.endpoint + " · " + (destination.fingerprint ?? "").slice(0, 10) + "…" : "—");
}

function isObjectStore(destination) {
  return destination.kind === "s3" || destination.kind === "azure-blob";
}

// The shape the editor shows: the one the service reports for an existing
// set, and straight to its destinations for a new one (ADR-0233).
function directShipOf(editor) {
  return editor.directShip ?? true;
}

// A held shared access signature past the expiry it states: every request
// under it would be refused, so the service sends none (ADR-0093).
function signatureLapsed(destination) {
  return destination.kind === "azure-blob" && destination.authorisedBy === "sas"
    && !!destination.signatureExpires && Date.parse(destination.signatureExpires) <= Date.now();
}

// The credential goes to the console's own endpoint, which seals it to the
// service for this destination (and an access key's id) under its kind's
// purpose (ADR-0091, ADR-0093): the command relay is never sent the secret.
// Answers the service's lines, or null when refused.
async function storeCredential(destinationName, credentialKind, accessKeyId, secret) {
  let response;
  try {
    response = await fetch("/api/destination-credentials", {
      method: "POST",
      headers: session
        ? { "Content-Type": "application/json", "Authorization": "Bearer " + token, "X-FallbackPlan-Session": session }
        : { "Content-Type": "application/json", "Authorization": "Bearer " + token },
      body: JSON.stringify(credentialKind === "access-key"
        ? { destinationName, accessKeyId, secretAccessKey: secret }
        : { destinationName, credentialKind, secret }),
    });
  } catch {
    toast("warn", credentialKind === "shared-key" ? word("Cred_NoAnswerAccountKey")
      : credentialKind === "sas" ? word("Cred_NoAnswerSas") : word("Cred_NoAnswerAccessKey"), { words: true });
    return null;
  }
  const body = await safeJson(response);
  if (response.ok && body?.outcome === "stored") return body.lines ?? [];
  // Why the console process did not store it is its own words, not the page's.
  const why = body?.detail ?? body?.message;
  if (why) toast("bad", why);
  else {
    toast("bad", credentialKind === "shared-key" ? word("Cred_NotStoredAccountKey")
      : credentialKind === "sas" ? word("Cred_NotStoredSas") : word("Cred_NotStoredAccessKey"), { words: true });
  }
  return null;
}

function destinationHeading(kind, isNew) {
  if (!isNew) return word("DestEdit_TitleEdit");
  return kind === "peer" ? word("DestEdit_TitlePeer")
    : kind === "s3" ? word("DestEdit_TitleS3")
    : kind === "azure-blob" ? word("DestEdit_TitleAzure")
    : word("DestEdit_TitleLocal");
}

function s3Fields(destination) {
  const held = destination?.accessKeyStored === true;
  const addressing = destination?.addressing ?? "path";
  return `
      <label class="field" for="dest-endpoint">${esc(word("DestEdit_Endpoint"))} <span class="plain">${esc(word("DestEdit_EndpointS3", "https://…"))}</span></label>
      <input type="text" id="dest-endpoint" class="mono" spellcheck="false" value="${esc(destination?.endpoint ?? "")}"
        placeholder="https://objects.example.net">
      <div class="field-row wrap">
        <label class="mini">${esc(word("S3_Bucket"))} <input type="text" id="dest-bucket" class="mono" spellcheck="false"
          value="${esc(destination?.bucket ?? "")}"></label>
        <label class="mini">${esc(word("S3_Region", "us-east-1"))} <input type="text" id="dest-region" class="mono" spellcheck="false"
          value="${esc(destination?.region ?? "")}" placeholder="us-east-1"></label>
        <label class="mini">${esc(word("S3_Prefix"))} <input type="text" id="dest-prefix" class="mono" spellcheck="false"
          value="${esc(destination?.prefix ?? "")}" placeholder="${esc(word("S3_PrefixPlaceholder"))}"></label>
        <label class="mini">${esc(word("S3_Addressing"))}
          <select id="dest-addressing">${["path", "virtual-host"].map(option =>
            `<option value="${option}" ${option === addressing ? "selected" : ""}>${option}</option>`).join("")}
          </select></label>
      </div>
      <p class="subtle" id="dest-key-held">${esc(held ? word("S3_KeyHeld") : word("S3_KeyNone"))}</p>
      <div class="field-row wrap">
        <label class="mini">${esc(word("S3_KeyId"))} <input type="text" id="dest-key-id" class="mono" spellcheck="false"
          autocomplete="off"></label>
        <label class="mini">${esc(word("S3_Secret"))} <input type="password" id="dest-secret" autocomplete="new-password"></label>
      </div>`;
}

function azureBlobFields(destination) {
  const held = destination?.accessKeyStored === true ? destination?.authorisedBy : null;
  const expires = destination?.signatureExpires ? destination.signatureExpires.slice(0, 10) : null;
  const heldText = held === "sas"
    ? (!expires ? word("Azure_HeldSas")
      : signatureLapsed(destination) ? word("Azure_HeldSasExpired", expires) : word("Azure_HeldSasUntil", expires))
    : held === "shared-key" ? word("Azure_HeldKey")
    : word("Azure_HeldNone");
  const kind = held === "sas" ? "sas" : "shared-key";
  return `
      <div class="field-row wrap">
        <label class="mini">${esc(word("Azure_Account"))} <input type="text" id="dest-account" class="mono" spellcheck="false"
          value="${esc(destination?.account ?? "")}"></label>
        <label class="mini">${esc(word("Azure_Container"))} <input type="text" id="dest-container" class="mono" spellcheck="false"
          value="${esc(destination?.container ?? "")}"></label>
        <label class="mini">${esc(word("Azure_Prefix"))} <input type="text" id="dest-prefix" class="mono" spellcheck="false"
          value="${esc(destination?.prefix ?? "")}" placeholder="${esc(word("Azure_PrefixPlaceholder"))}"></label>
      </div>
      <label class="field" for="dest-endpoint">${esc(word("DestEdit_Endpoint"))} <span class="plain">${esc(word("DestEdit_EndpointAzure", "https://…"))}</span></label>
      <input type="text" id="dest-endpoint" class="mono" spellcheck="false" value="${esc(destination?.endpoint ?? "")}"
        placeholder="${esc(word("Azure_EndpointPlaceholder"))}">
      <p class="subtle" id="dest-key-held">${esc(heldText)}</p>
      <div class="field-row wrap">
        <label class="mini">${esc(word("Azure_Credential"))}
          <select id="dest-credential-kind">${[["shared-key", word("Azure_KindKey")], ["sas", word("Azure_KindSas")]].map(
            ([value, label]) => `<option value="${value}" ${value === kind ? "selected" : ""}>${esc(label)}</option>`).join("")}
          </select></label>
        <label class="mini">${esc(word("Azure_Secret"))} <input type="password" id="dest-secret" autocomplete="new-password"></label>
      </div>`;
}

function openDestEditor(kind, destination) {
  const isNew = !destination?.id;
  const domains = ["", "same-volume", "same-machine", "same-site", "independent"];
  // A local destination's cadences left blank take the default; any other's are off.
  const local = kind === "local-path";
  const blank = local ? word("DestEdit_Default") : word("DestEdit_Never");
  openDialog(`<div id="dest-editor"${inWords()}>
    <h3>${esc(destinationHeading(kind, isNew))}</h3>
    ${kind === "peer" ? `<p class="dlg-sub">${esc(word("DestEdit_LeadPeer"))}</p>` : ""}
    ${kind === "s3" ? `<p class="dlg-sub">${esc(word("DestEdit_LeadS3"))}</p>` : ""}
    ${kind === "azure-blob" ? `<p class="dlg-sub">${esc(word("DestEdit_LeadAzure"))}</p>` : ""}
    <label class="field" for="dest-name">${esc(word("DestEdit_Name"))} <span class="plain">${esc(word("DestEdit_NameNote"))}</span></label>
    <input type="text" id="dest-name" spellcheck="false" value="${esc(destination?.name ?? "")}">
    ${kind === "local-path" ? `
      <label class="field" for="dest-path">${esc(word("DestEdit_Folder"))}</label>
      <div class="field-row">
        <input type="text" id="dest-path" class="mono" spellcheck="false" value="${esc(destination?.path ?? "")}">
        <button type="button" class="btn" data-action="picker-browse" data-browser="dest-browser" data-input="dest-path"
          aria-expanded="false" aria-controls="dest-browser">${esc(word("DestEdit_Browse"))}</button>
      </div>
      <div id="dest-browser" hidden></div>` : kind === "s3" ? s3Fields(destination)
      : kind === "azure-blob" ? azureBlobFields(destination) : `
      <label class="field" for="dest-fp">${esc(word("DestEdit_Peer"))}</label>
      <select id="dest-fp">${S.pairings.map(pairing =>
        `<option value="${esc(pairing.fingerprint)}" ${pairing.fingerprint === destination?.fingerprint ? "selected" : ""}>
           ${esc(word("DestEdit_PeerChoice", pairing.label, pairing.fingerprint.slice(0, 12), pairing.role))}</option>`).join("")}
      </select>
      <label class="field" for="dest-endpoint">${esc(word("DestEdit_Endpoint"))} <span class="plain">${esc(word("DestEdit_EndpointPeer"))}</span></label>
      <input type="text" id="dest-endpoint" class="mono" spellcheck="false" value="${esc(destination?.endpoint ?? "")}">`}
    <div class="field-row wrap">
      <label class="mini">${esc(word("DestEdit_Domain"))}
        <select id="dest-domain">${domains.map(domain =>
          `<option value="${domain}" ${domain === (destination?.failureDomain ?? "") ? "selected" : ""}>${esc(domain || word("DestEdit_DomainDerive"))}</option>`).join("")}
        </select></label>
      <label class="mini">${esc(local ? word("DestEdit_SweepLocal") : word("DestEdit_SweepOther"))}
        <input type="text" id="dest-sweep" class="num"
        value="${destination?.deepVerifyIntervalDays ?? ""}" placeholder="${esc(blank)}"></label>
      <label class="mini">${esc(word("DestEdit_Priority"))} <input type="text" id="dest-priority" class="num" value="${destination?.priority ?? ""}"></label>
      <label class="mini">${esc(word("DestEdit_Limit", "2 MiB/s"))} <input type="text" id="dest-limit"
        value="${esc(destination?.transferLimit ?? "")}" placeholder="${esc(word("DestEdit_LimitPlaceholder", "2 MiB/s"))}"></label>
      <label class="mini">${esc(local ? word("DestEdit_DrillLocal") : word("DestEdit_DrillOther"))}
        <input type="text" id="dest-drill" class="num"
        value="${esc(destination?.drillIntervalDays ?? "")}" placeholder="${esc(blank)}"></label>
      <label class="mini">${esc(word("DestEdit_ProofShare"))}
        <input type="text" id="dest-proof-share" class="num"
        value="${esc(destination?.newBackupProofShare ?? "")}" placeholder="${esc(word("DestEdit_Default"))}"></label>
      <label class="mini">${esc(word("DestEdit_Rotation"))}
        <input type="text" id="dest-rotation-sample" class="num"
        value="${esc(destination?.rotationSample ?? "")}" placeholder="${esc(word("DestEdit_Default"))}"></label>
      <label class="mini">${esc(word("DestEdit_Away"))}
        <input type="text" id="dest-offline-days" class="num"
        value="${esc(destination?.offlineWarningDays ?? "")}" placeholder="${esc(word("DestEdit_Default"))}"></label>
    </div>
    <p class="subtle">${esc(word("DestEdit_Note"))}</p>
    <div class="dlg-actions">
      <button type="button" class="btn" data-action="close-dialog">${esc(word("DestEdit_Cancel"))}</button>
      <button type="button" class="btn primary" data-action="dest-save" data-kind="${esc(kind)}" data-id="${esc(destination?.id ?? "")}">
        ${esc(isNew ? word("DestEdit_Declare") : word("DestEdit_Save"))}</button>
    </div></div>`);
  document.getElementById("dest-name").focus();
}

// Browse says whether the picker beneath it is open (WCAG 4.1.2). A picker
// shut takes the control that had focus with it, so its callers give focus
// to what is left: the field a choice filled, else Browse.
function shutFolderPicker(browserId) {
  const host = document.getElementById(browserId);
  if (host) host.hidden = true;
  const browse = document.querySelector(`[data-action="picker-browse"][data-browser="${CSS.escape(browserId)}"]`);
  browse?.setAttribute("aria-expanded", "false");
  return browse;
}

// One picker serves every folder-shaped input — the set root, the restore
// output, the local destination path — routed by data attributes so each
// dialog can host its own browser div. Choosing fills the input; the input
// stays editable, so naming a not-yet-existing subfolder still works.
async function renderFolderPicker(browserId, inputId, path) {
  const host = document.getElementById(browserId);
  if (!host) return;
  host.hidden = false;
  document.querySelector(`[data-action="picker-browse"][data-browser="${CSS.escape(browserId)}"]`)
    ?.setAttribute("aria-expanded", "true");
  const listing = await run({ command: "browse_folders", path }, { errToast: word("Toast_ListingRefused") });
  if (listing?.result !== "folder_listing") {
    const held = host.contains(document.activeElement) || document.activeElement === document.body;
    const browse = shutFolderPicker(browserId);
    if (held) browse?.focus();
    return;
  }
  host.dataset.path = listing.path ?? "";

  const ids = `data-browser="${esc(browserId)}" data-input="${esc(inputId)}"`;
  // A picker drawn inside a part said from the words takes that part's mark;
  // drawn anywhere else, it carries its own.
  const mark = host.closest("[lang]")?.lang === WORDS_LANG ? "" : inWords();
  host.innerHTML = `
    <div class="picker"${mark}>
      <div class="picker-head">
        <span class="mono">${esc(listing.path ?? word("Picker_ThisMachine"))}</span>
        <span>
          ${listing.path ? `<button type="button" class="btn tiny" data-action="picker-to" ${ids} data-path="${esc(listing.parent ?? "")}">${ico("↑")} ${esc(word("Picker_Up"))}</button>
          <button type="button" class="btn tiny" data-action="picker-choose" ${ids} data-path="${esc(listing.path)}">${esc(word("Picker_ChooseHere"))}</button>` : ""}
        </span>
      </div>
      ${listing.folders.map(folder => `
        <div class="picker-row ${folder.hidden ? "dim" : ""}">
          <button type="button" class="link-button" data-action="picker-to" ${ids} data-path="${esc(folder.path)}">${ico("📁")} ${esc(folder.name)}</button>
          ${folder.inaccessible ? `<span class="detail">${esc(word("Picker_NotReadable"))}</span>`
            : `<button type="button" class="btn tiny" data-action="picker-choose" ${ids} data-path="${esc(folder.path)}">${esc(word("Picker_Choose"))}</button>`}
        </div>`).join("") || `<p class="subtle">${esc(word("Picker_Empty"))}</p>`}
    </div>`;
  leaveRoomForOverlays();
}

/* ----- the passphrase gate (FR-WOR-007, ADR-0089) ----- */
//
// Every look at a backup's files — a snapshot's listing, a run's changes or
// failures, a set's comparison — first opens a restore source under a grant
// the passphrase derives, and the next look asks again. The passphrase goes
// to this console process and no further: it is derived there under the
// facts the service publishes for each set, and what the service gets is a
// grant sealed to it, for a source that serves only this session.

let G = null; // a pending unlock: { set, why, resolve, said }
let B = null; // the open snapshot browser: { source, snapshot }

/** Asks the console process for a grant per set the passphrase opens. */
async function gateGrants(passphrase) {
  let response;
  try {
    response = await fetch("/api/restore-gate", {
      method: "POST",
      headers: session
        ? { "Content-Type": "application/json", "Authorization": "Bearer " + token, "X-FallbackPlan-Session": session }
        : { "Content-Type": "application/json", "Authorization": "Bearer " + token },
      body: JSON.stringify({ passphrase }),
    });
  } catch {
    return { outcome: "unavailable", detail: null, unanswered: true };
  }
  // When the console process gives no reason, each place that asked says so in its own words.
  const body = await safeJson(response);
  if (!response.ok) return { outcome: "unavailable", detail: body?.message ?? null, unsaid: !body?.message };
  return { outcome: body?.outcome ?? "unavailable", detail: body?.detail ?? null, grants: body?.grants ?? {} };
}

/**
 * Asks for the passphrase, then opens a source of the set `find` names under
 * its grant. Resolves with the source's id, or null when the person stops or
 * the set is not configured here — a grant is derived per configured set, so
 * no passphrase could open one that is not.
 */
async function unlockSource(find, why) {
  let set = find();
  if (!set) { await refreshSets(); set = find(); }
  if (!set) {
    toast("warn", word("Gate_NotConfigured"), { words: true });
    return null;
  }
  if (G) { const pending = G; G = null; pending.resolve(null); }
  return new Promise(resolve => {
    G = { set, why, resolve, said: null, refused: false };
    gateRender();
  });
}

function gateRender() {
  openDialog(`
    <div id="passphrase-gate"${inWords()}>
    <h3>${esc(word("Gate_Title"))}</h3>
    <p class="dlg-sub">${wordHtml("Gate_Lead", esc(G.why), `<b>${esc(G.set.name)}</b>`)}</p>
    <label class="field" for="gate-passphrase">${esc(word("Gate_Passphrase"))}</label>
    <input type="password" id="gate-passphrase" autocomplete="current-password" aria-describedby="gate-said"${G.refused ? ` aria-invalid="true"` : ""}>
    <div id="gate-said" role="alert">${gateSaidHtml()}</div>
    <div class="dlg-actions">
      <button type="button" class="btn" data-action="close-dialog">${esc(word("Gate_Cancel"))}</button>
      <button type="button" class="btn primary" data-action="gate-unlock">${esc(word("Gate_Unlock"))}</button>
    </div>
    </div>`);
  document.getElementById("gate-passphrase")?.focus();
}

function gateSaidHtml() {
  return G.said ? `<ul class="warnings"><li>${esc(G.said)}</li></ul>` : "";
}

// A refusal is written into the gate's alert region, which stands from the
// gate's opening, rather than drawn with a gate drawn afresh: a screen reader
// announces a change inside a region it already knows, and commonly not one
// that arrives with its message (WCAG 4.1.3, ADR-0036 Amendment 16). The
// passphrase is taken afresh, as a gate drawn again would take it.
function gateSay(message, refused = false) {
  G.said = message;
  G.refused = refused;
  const said = document.getElementById("gate-said");
  const field = document.getElementById("gate-passphrase");
  if (!said || !field) { gateRender(); return; }
  said.innerHTML = gateSaidHtml();
  markRefused(field, refused);
  field.value = "";
  field.focus();
}

/** The set a snapshot or run belongs to, by id. */
function setById(backupSetId) {
  return S.sets.find(s => s.id === backupSetId) ?? null;
}

/* ----- snapshot browser ----- */

// The service closes a restore source left untouched for thirty minutes. One
// the wizard or the browser holds is touched every ten, hidden tab or not, so
// a person who steps away comes back to it still open. Twenty hours after the
// last key or press in the page it is left to lapse as one abandoned: WCAG
// 2.2.1 asks no more, and a tab forgotten in the background would otherwise
// hold a replica open for as long as its session lasts (ADR-0036 Amendment 30).
const HELD_SOURCE_TOUCH_MS = 10 * 60 * 1000;
const LEFT_ALONE_LIMIT_MS = 20 * 60 * 60 * 1000;
let lastInput = Date.now();

function touchHeldSources() {
  if (Date.now() - lastInput >= LEFT_ALONE_LIMIT_MS) return;
  const snapshot = W?.source ? W.snapshot ?? W.source.snapshots?.[0] : null;
  if (snapshot) api({ command: "list_directory", snapshotId: snapshot.snapshotId, path: null, source: W.source.sourceId }).catch(() => {});
  if (B?.snapshot) api({ command: "list_directory", snapshotId: B.snapshot, path: null, source: B.source }).catch(() => {});
}

// The service lets a session go that nothing has used for eight hours
// (ADR-0045 §5). A page on show uses its session with every poll, but one
// hidden polls for nothing, so a person who stepped away came back to the
// sign-in. A hidden page asks for the service's description, which renews the
// session, in any hour it has sent nothing else, and stops at the same twenty
// hours after the last key or press (ADR-0036 Amendment 35).
const SESSION_RENEW_MS = 60 * 60 * 1000;
let sessionPresentedAt = Date.now();

function renewSession() {
  if (!session || !document.hidden) return;
  if (Date.now() - lastInput >= LEFT_ALONE_LIMIT_MS) return;
  if (Date.now() - sessionPresentedAt < SESSION_RENEW_MS) return;
  api({ command: "describe_service" }).catch(() => {});
}

async function openBrowser(snapshotId, path) {
  if (!B) return;
  const result = await run(
    { command: "list_directory", snapshotId, path: path || null, source: B.source }, { errToast: word("Browse_Refused") });
  if (result?.result !== "directory") return;

  const parts = path ? path.split("/") : [];
  const crumbs = [`<button type="button" class="link-button" data-action="browse-to" data-snapshot="${esc(snapshotId)}" data-path="">${esc(word("Browse_Root"))}</button>`];
  let walked = "";
  for (const part of parts) {
    walked = walked ? walked + "/" + part : part;
    crumbs.push(`<span class="sep">/</span><button type="button" class="link-button" data-action="browse-to" data-snapshot="${esc(snapshotId)}" data-path="${esc(walked)}">${esc(part)}</button>`);
  }

  // The set's own snapshots, newest first as the service lists them — the
  // time machine's rail for the older/newer jumps at the same path.
  const here = S.snapshots.find(row => row.snapshotId === snapshotId);
  const rail = here ? S.snapshots.filter(row => row.backupSetId === here.backupSetId) : [];
  const at = rail.findIndex(row => row.snapshotId === snapshotId);
  const older = at >= 0 ? rail[at + 1] : null;
  const newer = at > 0 ? rail[at - 1] : null;

  const CHANGE = { new: ["accent", word("Browse_New")], changed: ["warn", word("Browse_Changed")], same: ["", ""] };
  const kinds = {
    directory: ["📁", word("Browse_Folder")], file: ["📄", word("Browse_File")],
    symlink: ["🔗", word("Browse_Link")], special: ["⚙️", word("Browse_Special")],
  };
  const rows = result.entries.map(entry => {
    const childPath = path ? path + "/" + entry.name : entry.name;
    const isDir = entry.kind === "directory";
    const [changeCls, changeLabel] = CHANGE[entry.change] ?? ["", ""];
    return `<tr class="${isDir ? "rowlink" : ""}" ${isDir ? `data-action-row="browse-to" data-snapshot="${esc(snapshotId)}" data-path="${esc(childPath)}"` : ""}>
      <td><span class="kind-ico">${kinds[entry.kind] ? said(...kinds[entry.kind]) : ico("•")}</span> ${isDir
        ? `<button type="button" class="link-button" data-action="browse-to" data-snapshot="${esc(snapshotId)}" data-path="${esc(childPath)}">${esc(entry.name)}</button>`
        : esc(entry.name)}${entry.kind === "symlink" ? ` <span class="detail">${esc(word("Browse_Symlink"))}</span>` : ""}
          ${changeLabel ? ` <span class="badge ${changeCls}">${esc(changeLabel)}</span>` : ""}</td>
      <td class="detail">${entry.modifiedAt ? esc(fmtWhen(entry.modifiedAt)) : ""}</td>
      <td class="num">${entry.kind === "file" ? fmtBytes(entry.length) : ""}</td>
      <td><button type="button" class="btn small" data-action="restore" data-snapshot="${esc(snapshotId)}" data-path="${esc(childPath)}">${esc(word("Browse_Restore"))}</button></td>
    </tr>`;
  }).join("");

  // What the previous snapshot held here and this one does not: absence is
  // how a snapshot says "deleted" (FR-SNP-002), shown rather than implied.
  const deleted = (result.deleted ?? []).map(name => `
    <tr class="gone" title="${esc(word("Browse_Gone"))}">
      <td><span class="kind-ico">${ico("🕓")}</span> <s>${esc(name)}</s> <span class="badge bad">${esc(word("Browse_Deleted"))}</span></td>
      <td class="detail" colspan="2"></td>
      <td>${result.previousSnapshotId ? `<button type="button" class="btn small" data-action="browse-to"
        data-snapshot="${esc(result.previousSnapshotId)}" data-path="${esc(path)}">${esc(word("Browse_ViewPrevious"))}</button>` : ""}</td>
    </tr>`).join("");

  const legend = esc(result.previousSnapshotId
    ? word("Browse_Against", result.previousSnapshotId.slice(0, 12))
    : word("Browse_First"));
  const shown = `<span class="mono">${esc(snapshotId.slice(0, 24))}…</span>`;

  openDialog(`<div id="browse"${inWords()}>
    <h3>${esc(word("Browse_Title"))}</h3>
    <p class="dlg-sub">${here
      ? wordHtml("Browse_Captured", shown, esc(fmtWhen(here.capturedAt)), legend)
      : wordHtml("Browse_Uncaptured", shown, legend)}</p>
    <div class="actions-row">
      <button type="button" class="btn small" data-action="browse-to" ${older ? `data-snapshot="${esc(older.snapshotId)}" data-path="${esc(path)}"` : "disabled"}>${
        esc(older ? word("Browse_OlderAgo", rel(older.capturedAt)) : word("Browse_Older"))}</button>
      <button type="button" class="btn small" data-action="browse-to" ${newer ? `data-snapshot="${esc(newer.snapshotId)}" data-path="${esc(path)}"` : "disabled"}>${
        esc(newer ? word("Browse_NewerAgo", rel(newer.capturedAt)) : word("Browse_Newer"))}</button>
    </div>
    <div class="crumbs">${crumbs.join("")}</div>
    <div class="table-wrap"><table class="data">
      <thead><tr><th>${esc(word("Browse_Name"))}</th><th>${esc(word("Browse_Modified"))}</th><th class="num">${
        esc(word("Browse_Size"))}</th><th aria-label="${esc(word("Browse_Actions"))}"></th></tr></thead>
      <tbody>${(rows + deleted) || `<tr><td class="detail" colspan="4">${esc(word("Browse_Empty"))}</td></tr>`}</tbody>
    </table></div>
    <div class="dlg-actions">
      <button type="button" class="btn" data-action="restore" data-snapshot="${esc(snapshotId)}" data-path="${esc(path)}">${
        esc(path ? word("Browse_RestoreFolder") : word("Browse_RestoreSnapshot"))}</button>
      <button type="button" class="btn primary" data-action="close-dialog">${esc(word("Browse_Close"))}</button>
    </div></div>`);
}

/* ----- the guided restore wizard (ADR-0041) ----- */
//
// Six steps: unlock -> source -> effective date -> files -> target ->
// review/run. The passphrase is checked by the CONSOLE PROCESS against the
// key the service publishes for each set (/api/restore-gate) and never sent
// to the service, which gets a grant sealed to it; the restore itself reads
// through a server-side source handle opened under that grant — the staging
// archive, a local replica, or a peer's replica over the wire (FR-WOR-007).

let W = null;

function openRestoreWizard(prefill) {
  W = {
    step: 1,
    passphrase: "",
    gate: null,               // null | "verified" | "wrong" | "unavailable"
    gateDetail: null,
    grants: null,             // sealed restore grant per set id (ADR-0042); opaque hex
    sets: [], dests: [],
    setName: null, destinationName: null,
    source: null,             // RestoreSourceOpenedResult
    date: new Date().toISOString().slice(0, 10),
    dateShown: false,         // the date step has been on show, so its day is the person's
    snapshot: null,           // the resolved SnapshotDescriptor
    provenAt: null,           // the destination the snapshot was chosen as proven at (ADR-0199 Amendment 7)
    tree: new Map(),          // snapshot path ("" = root) -> DirectoryResult|null, plus open flags
    open: new Set([""]),
    marks: new Map(),         // snapshot path -> "on"|"off"; unmarked inherit, default off
    target: "folder",
    output: "",
    existing: "rename",
    plan: null,
    planFailed: false,        // the plan was asked for and did not come
    result: null,
    prefill: prefill?.snapshotId ? prefill : null,
    // A run left unfinished, resumed by its name alone (ADR-0116): asked
    // again as it was asked, so the date, files and target are not chosen.
    resume: prefill?.resume ?? null,
    resumePlan: null,         // the resume's plan, as the service made it (ADR-0121)
    resumePlanFailed: false,  // the resume's plan was asked for and did not come
    resumeOffer: null,        // the resume a result offers, being planned (ADR-0123)
    // A kept plan run as it was approved (ADR-0118): the run as kept, planned
    // again through the source opened, and run only where nothing changed.
    kept: prefill?.kept ?? null,
    held: null,
    heldFailed: false,
  };
  dialog.classList.add("wide");
  rstRender();
  document.getElementById("rst-passphrase")?.focus();
}

const RST_STEPS = [
  word("Rst_StepUnlock"), word("Rst_StepSource"), word("Rst_StepDate"),
  word("Rst_StepFiles"), word("Rst_StepTarget"), word("Rst_StepRestore"),
];

function rstHeader() {
  return `<h3>${esc(word("Rst_Title"))}</h3>
    <div class="rst-steps">${RST_STEPS.map((name, index) => `
      <span class="rst-step ${index + 1 === W.step ? "now" : index + 1 < W.step ? "done" : ""}"${index + 1 === W.step ? ` aria-current="step"` : ""}>${esc(word("Rst_Step", index + 1, name))}${index + 1 < W.step ? ` ${said("✓", word("Rst_StepDone"))}` : ""}</span>`).join("")}
    </div>`;
}

function rstNav(continueLabel = word("Rst_Next"), danger = false) {
  return `<div class="dlg-actions">
    <button type="button" class="btn" data-action="close-dialog">${esc(word("Rst_Cancel"))}</button>
    ${W.step > 1 ? `<button type="button" class="btn" data-action="rst-back">${esc(word("Rst_Back"))}</button>` : ""}
    <button type="button" class="btn ${danger ? "danger" : "primary"}" data-action="rst-continue">${esc(continueLabel)}</button>
  </div>`;
}

function rstRender() {
  const body = [rstStep1, rstStep2, rstStep3, rstStep4, rstStep5, rstStep6][W.step - 1]();
  openDialog(`<div id="rst"${inWords()}>${rstHeader()}${body}</div>`);
  if (W.step === 4) rstPaintTriState();
}

/* step 1 — unlock */
function rstStep1() {
  return `
    <p class="dlg-sub">${wordHtml("Rst_UnlockLead", `<b>${wordHtml("Rst_UnlockLeadBold")}</b>`)}</p>
    <label class="field" for="rst-passphrase">${esc(word("Rst_Passphrase"))}</label>
    <input type="password" id="rst-passphrase" autocomplete="current-password" value="${esc(W.passphrase)}">
    ${W.gate === "wrong" ? `<ul class="warnings"><li>${esc(word("Rst_Wrong"))}</li></ul>` : ""}
    ${W.gate === "unavailable" ? `
      <ul class="warnings"><li>${esc(W.gateDetail ? word("Rst_CannotCheck", W.gateDetail) : word("Rst_CannotCheckUnsaid"))}</li></ul>` : ""}
    ${rstNav()}`;
}

/* step 2 — source */
function rstStep2() {
  const options = [];
  // A direct-ship set stages nothing, so offering "this machine's staging
  // archive" would name a copy that does not exist: what is here is the
  // set's records, and the content comes from its destinations as it reads.
  const chosen = W.sets.find(candidate => candidate.name === W.setName);
  const here = chosen?.directShip
    ? `<b>${esc(word("Rst_HereRecords"))}</b> <span class="detail">${esc(word("Rst_HereRecordsDetail"))}</span>`
    : `<b>${esc(word("Rst_HereStaging"))}</b> <span class="detail">${esc(word("Rst_HereStagingDetail"))}</span>`;
  const mono = value => `<span class="mono">${esc(value ?? "")}</span>`;
  options.push(`
    <label class="radio-block"><input type="radio" name="rst-src" value="staging" ${W.destinationName === null ? "checked" : ""}>
      ${here}</label>`);
  for (const destination of W.dests) {
    if (destination.kind !== "local-path" && destination.kind !== "peer" && !isObjectStore(destination)) continue;
    const label = destination.kind === "local-path"
      ? wordHtml("Rst_ReplicaAt", mono(destination.path))
      : destination.kind === "s3"
        ? wordHtml("Rst_ReplicaBucket", mono(destination.bucket))
        : destination.kind === "azure-blob"
          ? wordHtml("Rst_ReplicaContainer", mono(destination.container), mono(destination.account))
          : wordHtml("Rst_ReplicaPeer", mono(destination.endpoint));
    options.push(`
      <label class="radio-block"><input type="radio" name="rst-src" value="${esc(destination.name)}"
        ${W.destinationName === destination.name ? "checked" : ""}>
        <b>${esc(destination.name)}</b> <span class="detail">${label}</span></label>`);
  }

  return `
    <p class="dlg-sub">${wordHtml("Rst_SourceLead", `<b>${wordHtml("Rst_SourceLeadBold")}</b>`)}</p>
    <label class="field" for="rst-set">${esc(word("Rst_Set"))}</label>
    <select id="rst-set" ${W.resume || W.kept ? "disabled" : ""}>${W.sets.map(set =>
      `<option ${set.name === W.setName ? "selected" : ""}>${esc(set.name)}</option>`).join("")}</select>
    <div class="field" id="rst-src-said">${esc(word("Rst_Source"))}</div>
    <div role="radiogroup" aria-labelledby="rst-src-said">${options.join("")}</div>
    ${W.sourceError ? `<ul class="warnings"><li>${esc(W.sourceError)}</li></ul>` : ""}
    ${rstNav(word("Rst_OpenSource"))}`;
}

/* step 3 — effective date */
function rstStep3() {
  const resolved = rstResolveSnapshot();
  const dates = [...new Set(W.source.snapshots.map(row =>
    new Date(Number(row.capturedAt)).toISOString().slice(0, 10)))];
  // A source with no backups goes no further than its own step, so there is
  // always a day to name here.
  const notes = W.source.warnings?.length
    ? `\n    <br><span class="rst-line">${wordHtml("Rst_SourceNotes", W.source.warnings.map(esc).join("; "))}</span>` : "";
  const holes = resolved
    ? [`<b>${esc(fmtWhen(resolved.capturedAt))}</b>`, `<span class="mono">${esc(resolved.snapshotId.slice(0, 16))}…</span>`, fmtCount(resolved.files)]
    : [];
  return `
    <p class="dlg-sub"><span class="rst-line">${wordHtml("Rst_DateLead", `<b>${wordHtml("Rst_DateLeadBold")}</b>`)}</span>${notes}</p>
    <label class="field" for="rst-date">${esc(word("Rst_Date"))}</label>
    <input type="date" id="rst-date" value="${esc(W.date)}">
    <p class="subtle">${wordHtml("Rst_BackupsFor", dates.map(esc).join(" · "))}</p>
    ${resolved
      ? `<p class="dlg-sub">${resolved.captureStatus === 1
          ? countedHtml(resolved.files, "Rst_Effective", ...holes)
          : countedHtml(resolved.files, "Rst_EffectivePartial", ...holes)}</p>`
      : `<ul class="warnings"><li>${wordHtml("Rst_NoneBefore", esc(fmtWhen(W.source.snapshots[0]?.capturedAt)))}</li></ul>`}
    ${rstNav()}`;
}

function rstResolveSnapshot() {
  // End of the chosen day, in this browser's clock — snapshots are stamped
  // in Unix ms, so the comparison is exact.
  const cutoff = new Date(W.date + "T23:59:59.999").getTime();
  const eligible = W.source.snapshots.filter(row => Number(row.capturedAt) <= cutoff);
  return eligible.length ? eligible[eligible.length - 1] : null;
}

/* step 4 — files */
function rstStep4() {
  return `
    <p class="dlg-sub">${wordHtml("Rst_FilesLead", `<b>${esc(fmtWhen(W.snapshot.capturedAt))}</b>`)}</p>
    ${W.provenAt ? `<p class="subtle" id="rst-proven-chosen">${wordHtml("Rst_ProvenChosen", esc(W.provenAt))}</p>` : ""}
    <div id="rst-tree" class="tree">${rstRenderDir("", 0)}</div>
    <div id="rst-summary" class="subtle">${rstSummary()}</div>
    ${rstNav()}`;
}

function rstListing(path) {
  if (W.tree.has(path)) return W.tree.get(path);
  W.tree.set(path, null); // one fetch per path
  run({ command: "list_directory", snapshotId: W.snapshot.snapshotId, path: path || null, source: W.source.sourceId })
    .then(result => {
      if (!W || W.snapshot === null) return;
      W.tree.set(path, result?.result === "directory" ? result : { entries: [] });
      if (W.step === 4) rstRender();
    });
  return null;
}

function rstIsUnder(child, parent) {
  return parent === "" ? child !== "" : child !== parent && child.startsWith(parent + "/");
}

function rstEffective(path) {
  let best = null;
  for (const [key, state] of W.marks) {
    if (key === path || (key === "" ? true : rstIsUnder(path, key))) {
      if (best === null || key.length > best.key.length) best = { key, state };
    }
  }
  return best?.state ?? "off";
}

function rstRenderDir(path, depth) {
  const listing = rstListing(path);
  if (listing === null) return `<p class="subtle">${"<span class='indent'></span>".repeat(depth)}${esc(word("Rst_Loading"))}</p>`;

  const rows = [];
  for (const entry of listing.entries) {
    const childPath = path ? path + "/" + entry.name : entry.name;
    const state = rstEffective(childPath);
    const isDir = entry.kind === "directory";
    const chosenWithin = isDir && [...W.marks].some(([key, mark]) => mark === "on" && rstIsUnder(key, childPath));
    rows.push(`
      <div class="tree-row ${state === "off" && !chosenWithin ? "off" : ""}">
        ${"<span class='indent'></span>".repeat(depth)}
        ${isDir ? twistHtml("rst-open", childPath, entry.name, W.open.has(childPath)) : `<span class="twist"></span>`}
        <input type="checkbox" class="mark" data-rst-mark="${esc(childPath)}" ${state === "on" ? "checked" : ""}
               aria-label="${esc(word("Rst_RestoreName", entry.name))}">
        <span class="kind-ico">${isDir ? said("📁", word("Rst_Folder")) : entry.kind === "symlink" ? said("🔗", word("Rst_Link")) : said("📄", word("Rst_File"))}</span>
        <span class="tree-name">${esc(entry.name)}</span>
        ${entry.kind === "file" ? `<span class="detail">${fmtBytes(entry.length)}</span>` : ""}
      </div>
      ${isDir && W.open.has(childPath) ? rstRenderDir(childPath, depth + 1) : ""}`);
  }

  return rows.join("") || `<p class="subtle">${"<span class='indent'></span>".repeat(depth)}${esc(word("Rst_Empty"))}</p>`;
}

function rstPaintTriState() {
  for (const box of document.querySelectorAll("#rst-tree input[data-rst-mark]")) {
    const path = box.dataset.rstMark;
    const state = rstEffective(path);
    box.indeterminate = [...W.marks].some(([key, mark]) => rstIsUnder(key, path) && mark !== state);
  }
}

function rstToggle(path) {
  const target = rstEffective(path) === "on" ? "off" : "on";
  for (const key of [...W.marks.keys()]) {
    if (rstIsUnder(key, path)) W.marks.delete(key);
  }
  W.marks.delete(path);
  if (rstEffective(path) !== target) W.marks.set(path, target);
  rstRender();
}

// marks + loaded listings -> the exact prefixes the plan takes. A folder
// ticked whole becomes one prefix; unticking inside it recurses to the kept
// siblings — exact, because the snapshot is frozen (unlike the set editor's
// wall, nothing new can appear here).
function rstCompile() {
  const prefixes = [];
  const walk = path => {
    const listing = W.tree.get(path);
    if (!listing) return; // not loaded: nothing below was ever marked
    for (const entry of listing.entries) {
      const childPath = path ? path + "/" + entry.name : entry.name;
      const state = rstEffective(childPath);
      const offBelow = [...W.marks].some(([key, mark]) => mark === "off" && rstIsUnder(key, childPath));
      const onBelow = [...W.marks].some(([key, mark]) => mark === "on" && rstIsUnder(key, childPath));
      if (state === "on") {
        if (offBelow) walk(childPath);
        else prefixes.push(childPath);
      } else if (onBelow) {
        walk(childPath);
      }
    }
  };
  walk("");
  return prefixes;
}

function rstSummary() {
  const prefixes = rstCompile();
  if (prefixes.length === 0) return esc(word("Rst_NothingSelected"));
  const shown = fmtList(prefixes.slice(0, 6).map(esc));
  return prefixes.length > 6
    ? countedHtml(prefixes.length, "Rst_SelectionsMore", `<b>${prefixes.length}</b>`, shown, prefixes.length - 6)
    : countedHtml(prefixes.length, "Rst_Selections", `<b>${prefixes.length}</b>`, shown);
}

/* step 5 — target */
function rstStep5() {
  const set = W.sets.find(candidate => candidate.name === W.setName);
  const roots = set ? rootsOf(set) : [];
  return `
    <p class="dlg-sub">${wordHtml("Rst_TargetLead",
      `<span id="rst-target-said">${wordHtml("Rst_TargetSaid")}</span>`, `<b>${wordHtml("Rst_TargetService")}</b>`)}</p>
    <div role="group" aria-labelledby="rst-target-said">
    <label class="radio-block"><input type="radio" name="rst-target" value="folder" ${W.target === "folder" ? "checked" : ""}>
      <b>${esc(word("Rst_TargetFolder"))}</b></label>
    <label class="field rst-indent" for="rst-output">${esc(word("Rst_OutputLabel"))}</label>
    <div class="field-row rst-indent">
      <input type="text" id="rst-output" class="mono" value="${esc(W.output)}" spellcheck="false"
             placeholder="${wordHtml("Rst_OutputHint", esc(W.date))}">
      <button type="button" class="btn" data-action="picker-browse" data-browser="rst-browser" data-input="rst-output"
              aria-expanded="false" aria-controls="rst-browser">${esc(word("Rst_Browse"))}</button>
    </div>
    <div id="rst-browser" hidden></div>
    <label class="radio-block"><input type="radio" name="rst-target" value="original" ${W.target === "original" ? "checked" : ""}
      ${roots.length === 0 ? "disabled" : ""}>
      <b>${esc(word("Rst_TargetOriginal"))}</b>
      <span class="detail">${roots.length ? fmtList(roots.map(esc)) : esc(word("Rst_NoRoots"))}</span></label>
    </div>
    <div class="field" id="rst-existing-said">${esc(word("Rst_ExistingSaid"))}</div>
    <div class="radio-row" role="radiogroup" aria-labelledby="rst-existing-said">
      <label><input type="radio" name="rst-existing" value="rename" ${W.existing === "rename" ? "checked" : ""}>
        ${wordHtml("Rst_KeepBoth", `<span class="mono">${wordHtml("Rst_RenamedAs", esc(W.date))}</span>`)}</label>
      <label><input type="radio" name="rst-existing" value="overwrite" ${W.existing === "overwrite" ? "checked" : ""}>
        ${esc(word("Rst_Overwrite"))}</label>
    </div>
    ${rstNav()}`;
}

// A file restored as an earlier version, with what its backup said of it.
// The backup's words are its snapshot's, kept in no language it names, and
// marked so; those that name the folder they were said of are the page's
// (ADR-0238 Amendment 5). A service before 1.121 names no folder and sends
// the two as one, so all of it is marked so.
function rstEarlierLine(version) {
  const kept = said => `<span${saidIn(null)}>${esc(said)}</span>`;
  const why = version.folder == null ? kept(version.detail)
    : wordHtml("Rst_EarlierFolder", esc(version.folder), kept(version.said));
  return `${esc(version.path)} — ${why}`;
}

// What the run read from each of the set's other copies, beside what its
// plan said it would (ADR-0075 Amendment 4).
function rstRunReadFrom(result) {
  const copies = result.readFrom ?? [];
  if (!copies.length) return "";
  const each = copies.map(copy => copy.readBytes != null
    ? countedHtml(copy.blobs, "Rst_RunCopySized", esc(fmtCount(copy.blobs)), esc(fmtBytes(copy.readBytes)), `<b>${esc(copy.name)}</b>`)
    : countedHtml(copy.blobs, "Rst_RunCopy", esc(fmtCount(copy.blobs)), `<b>${esc(copy.name)}</b>`));
  return `<p class="dlg-sub" id="rst-run-read-from">${wordHtml("Rst_RunReadFrom", fmtList(each))}</p>`;
}

// A run's outcome as its heading says it: the service's four by their words,
// and one from a newer service as it came.
function rstOutcome(outcome) {
  if (outcome === "complete") return word("Rst_ResultComplete");
  if (outcome === "failed") return word("Rst_ResultFailed");
  if (outcome === "cancelled") return word("Rst_ResultCancelled");
  if (outcome === "partial") return word("Rst_ResultPartial");
  return word("Rst_ResultOther", outcome);
}

/* step 6 — review, run, result */
function rstStep6() {
  if (W.result) {
    const clean = W.result.outcome === "complete";
    // A run that failed or was stopped can be resumed by the name the service
    // gave it (ADR-0110). A partial one skipped what this target cannot
    // hold, which a resume would skip again.
    const resumable = W.result.run && (W.result.outcome === "failed" || W.result.outcome === "cancelled");
    // The resume of this result, planned by the run's name before it is
    // asked (ADR-0123), once the person chooses to restore what is left.
    const offer = resumable && W.resumeOffer?.run === W.result.run ? W.resumeOffer : null;
    return `
      <h3>${ico(clean ? "✔" : "◐")} ${esc(rstOutcome(W.result.outcome))}</h3>
      <div class="plan-figures">
        <div class="fig"><b>${fmtCount(W.result.restored)}</b><span>${esc(word("Rst_FigWritten"))}</span></div>
        <div class="fig"><b>${fmtCount(W.result.failed)}</b><span>${esc(word("Rst_FigFailures"))}</span></div>
        <div class="fig"><b>${fmtCount(W.result.writtenBeside)}</b><span>${esc(word("Rst_FigBeside"))}</span></div>
        <div class="fig"><b>${fmtCount(W.result.displaced)}</b><span>${esc(word("Rst_FigAside"))}</span></div>
        ${W.result.readBytes != null ? `<div class="fig" id="rst-run-read"><b>${fmtBytes(W.result.readBytes)}</b><span>${esc(word("Rst_FigRead"))}</span></div>` : ""}
      </div>
      <p class="dlg-sub">${wordHtml("Rst_WrittenTo", `<span class="mono">${esc(W.result.outputDirectory)}</span>`,
        `<span class="mono">${esc(W.result.receiptPath ?? "—")}</span>`)}</p>
      ${W.result.failedSample?.length ? `<pre class="report">${esc(W.result.failedSample.join("\n"))}</pre>` : ""}
      ${W.result.readAround ? `<p class="dlg-sub">${esc(counted(W.result.readAround, "Rst_ReadAround", fmtCount(W.result.readAround)))}</p>
        ${W.result.readAroundSample?.length ? `<pre class="report">${esc(W.result.readAroundSample.join("\n"))}</pre>` : ""}` : ""}
      ${rstRunReadFrom(W.result)}
      ${W.result.notApplied?.length ? `<p class="dlg-sub">${esc(word("Rst_NotApplied"))}</p>
        <pre class="report" id="rst-not-applied">${esc(W.result.notApplied.join("\n"))}</pre>` : ""}
      ${W.result.foundInPlace ? `<p class="dlg-sub" id="rst-found-in-place">${esc(counted(
        W.result.foundInPlace, "Rst_FoundInPlace", fmtCount(W.result.foundInPlace)))}</p>` : ""}
      ${W.result.resumedWithin ? `<p class="dlg-sub" id="rst-resumed-within">${esc(counted(
        W.result.resumedWithin, "Rst_ResumedWithin", fmtCount(W.result.resumedWithin)))}</p>` : ""}
      ${W.result.earlierVersions ? `<div id="rst-earlier-restored"><p class="dlg-sub">${esc(counted(
        W.result.earlierVersions, "Rst_EarlierRestored", fmtCount(W.result.earlierVersions)))}</p>
        ${W.result.earlierVersionsListed?.length
          ? `<pre class="report">${W.result.earlierVersionsListed.map(rstEarlierLine).join("\n")}</pre>`
          : W.result.earlierVersionsSample?.length
            ? `<pre class="report">${W.result.earlierVersionsSample.map(line => `<span${saidIn(null)}>${esc(line)}</span>`).join("\n")}</pre>`
            : ""}</div>` : ""}
      ${resumable ? `<p class="dlg-sub">${esc(word("Rst_ResumeLead"))}</p>` : ""}
      ${offer ? rstResumeOffer(offer) : ""}
      <div class="dlg-actions">
        ${resumable && !offer ? `<button type="button" class="btn" id="rst-resume" data-action="rst-resume">${esc(word("Rst_RestoreLeft"))}</button>` : ""}
        ${offer ? `<button type="button" class="btn" id="rst-resume-confirm" data-action="rst-resume-confirm"${
          (offer.plan || offer.failed) && !rstShort(offer.plan) && !rstWider(offer.plan) ? "" : " disabled"}>${esc(word("Rst_RestoreLeft"))}</button>` : ""}
        <button type="button" class="btn primary" data-action="close-dialog">${esc(word("Rst_Close"))}</button>
      </div>`;
  }

  // A kept plan runs only as it was approved: planned again, and offered
  // under the typed word only where nothing the plan said has changed.
  if (W.kept) {
    const planned = W.kept.plannedAt ? fmtWhen(Date.parse(W.kept.plannedAt)) : null;
    const named = `<b>${esc(W.kept.name)}</b>`;
    const actions = (go) => `
      <div class="dlg-actions">
        <button type="button" class="btn" data-action="close-dialog">${esc(word("Rst_Cancel"))}</button>
        <button type="button" class="btn" data-action="rst-back">${esc(word("Rst_Back"))}</button>
        ${go}
      </div>`;
    if (!W.held) {
      return `
        <p class="dlg-sub">${esc(W.heldFailed ? word("Rst_KeptNotMade", W.heldFailed) : word("Rst_KeptPlanning"))}</p>
        ${actions("")}`;
    }
    if (W.held.changes.length) {
      return `
        <div id="rst-kept-changes">
          <p class="dlg-sub">${planned ? wordHtml("Rst_KeptChanged", named, esc(planned)) : wordHtml("Rst_KeptChangedUntimed", named)}</p>
          <ul class="warnings">${W.held.changes.map(change => `<li>${esc(change)}</li>`).join("")}</ul>
          <p class="dlg-sub">${esc(word("Rst_KeptChangedNothing"))}</p>
        </div>
        ${actions("")}`;
    }
    const now = W.held.plan;
    const figures = esc(fmtList([
      counted(now.files, "Rst_KeptFiles", fmtCount(now.files)),
      word("Rst_KeptMissing", fmtCount(now.missingObjects.length)),
      word("Rst_KeptArchived", fmtCount(now.archivedObjects?.length ?? 0)),
      counted(now.conflicts ?? 0, "Rst_KeptConflicts", fmtCount(now.conflicts ?? 0)),
    ]));
    return `
      <p class="dlg-sub" id="rst-kept-summary">${planned
        ? wordHtml("Rst_KeptAsKept", named, esc(planned), figures)
        : wordHtml("Rst_KeptAsKeptUntimed", named, figures)}</p>
      <p class="dlg-sub">${wordHtml("Rst_KeptRestores", describeKeptRun(W.kept))}</p>
      <label class="check"><input type="checkbox" id="rst-ignore-space"> ${esc(word("Rst_IgnoreSpace"))}</label>
      ${rstWiderChoice(now, 'data-arms="confirm-word"')}
      <label class="field" for="confirm-word">${wordHtml("Confirming_Type", "<b>restore</b>")}</label>
      <input type="text" id="confirm-word" class="confirm-word" autocomplete="off" spellcheck="false"
             data-action-input="confirm-word" data-word="restore" data-enables="rst-kept-go"${
               rstWider(now) ? ` data-needs="rst-ack-wider"` : ""}>
      ${actions(`<button type="button" class="btn primary" id="rst-kept-go" data-action="rst-kept-go" disabled>${esc(word("Rst_RunAsPlanned"))}</button>`)}`;
  }

  // A resume repeats a run that was confirmed when it began, as it was
  // asked; the service measures what it still writes. Its plan comes first
  // (ADR-0121), and a resume the service cannot plan is offered as before.
  if (W.resume) {
    const plan = W.resumePlan;
    const short = rstShort(plan);
    const details = plan ? rstPlanDetails(plan, 'data-action-change="rst-resume-arm"', W.resume.snapshotId)
      : W.resumePlanFailed ? rstUnplanned()
        : `<p class="subtle">${esc(word("Rst_ResumePlanning"))}</p>`;
    return `
      <p class="dlg-sub" id="rst-resume-summary">${wordHtml("Rst_ResumeSummary", describeRun(W.resume))}</p>
      <p class="dlg-sub">${esc(word("Rst_ResumeAbout"))}</p>
      ${details}
      <div class="dlg-actions">
        <button type="button" class="btn" data-action="close-dialog">${esc(word("Rst_Cancel"))}</button>
        <button type="button" class="btn" data-action="rst-back">${esc(word("Rst_Back"))}</button>
        <button type="button" class="btn primary" id="rst-resume-go" data-action="rst-resume-go"${
          (plan || W.resumePlanFailed) && !short && !rstWider(plan) ? "" : " disabled"}>${esc(word("Rst_RestoreLeft"))}</button>
      </div>`;
  }

  // The word confirms the plan shown above it, so its field takes nothing
  // until there is one (FR-RST-003) — and the plan's arrival re-renders this
  // step, which would throw away a word typed while it was on its way.
  const plan = W.plan;
  const figures = plan ? rstPlanDetails(plan, 'data-arms="confirm-word"', W.snapshot?.snapshotId, true)
    : `<p class="subtle">${esc(W.planFailed ? word("Rst_NoPlan") : word("Rst_Planning"))}</p>`;
  // The service names this machine's own archive by a token, and a
  // destination's replica by the destination's name.
  const from = W.source.location === "metadata store" || W.source.location === "staging"
    ? word("Rst_ReviewHere") : W.source.location;
  const to = W.target === "original" ? esc(word("Rst_ReviewOriginal")) : `<span class="mono">${esc(W.output)}</span>`;

  return `
    <p class="dlg-sub">${wordHtml("Rst_Review", `<b>${esc(fmtWhen(W.snapshot.capturedAt))}</b>`, `<b>${esc(from)}</b>`, `<b>${to}</b>`,
      esc(W.existing === "rename" ? word("Rst_ReviewRename") : word("Rst_ReviewOverwrite")))}</p>
    ${figures}
    <label class="field" for="confirm-word">${wordHtml("Confirming_Type", "<b>restore</b>")}</label>
    <input type="text" id="confirm-word" class="confirm-word" autocomplete="off" spellcheck="false"
           data-action-input="confirm-word" data-word="restore" data-enables="rst-run-go"${rstNeeds(plan)}${plan ? "" : " disabled"}>
    <div class="dlg-actions">
      <button type="button" class="btn" data-action="close-dialog">${esc(word("Rst_Cancel"))}</button>
      <button type="button" class="btn" data-action="rst-back">${esc(word("Rst_Back"))}</button>
      ${plan ? `<button type="button" class="btn" id="rst-keep-plan" data-action="rst-keep-plan"
        title="${esc(word("Rst_KeepPlanTitle", "restore --export"))}">${esc(word("Rst_KeepPlan"))}</button>` : ""}
      <button type="button" class="btn danger" id="rst-run-go" data-action="rst-run" disabled>${esc(word("Rst_Run"))}</button>
    </div>`;
}

/* What a resume whose plan could not be made offers, since its run may still be refused for room or for a folder. */
function rstUnplanned() {
  return `<p class="subtle">${esc(word("Rst_ResumeNotPlanned"))}</p>
    <label class="check"><input type="checkbox" id="rst-ignore-space"> ${esc(word("Rst_IgnoreSpace"))}</label>
    <label class="check"><input type="checkbox" id="rst-ack-wider"> ${esc(word("Rst_AckWiderUnplanned"))}</label>`;
}

/* The plan of the resume a result offers, as a resume's plan is shown (ADR-0123). */
function rstResumeOffer(offer) {
  if (offer.plan) {
    return rstPlanDetails(
      offer.plan, 'data-action-change="rst-resume-arm" data-arms-button="rst-resume-confirm"', W.snapshot?.snapshotId);
  }
  if (offer.failed) return rstUnplanned();
  return `<p class="subtle">${esc(word("Rst_ResumePlanning"))}</p>`;
}

/* Whether a volume the run writes to has less free than it needs (FR-RST-003). */
function rstShort(plan) {
  return (plan?.space ?? []).some(need => need.availableBytes != null && need.availableBytes < need.neededBytes);
}

/*
 * Whether the run would open a file, or a folder it makes, wider than it
 * was, which the service refuses unless the run acknowledges it (ADR-0178
 * Amendments 1 and 4).
 */
function rstWider(plan) {
  return (plan?.openedWider ?? 0) > 0 || (plan?.openedWiderFolders ?? 0) > 0;
}

/* The files and the folders a plan counts as opened wider, as a person reads them. */
function rstWiderCount(plan) {
  const files = (plan?.openedWider ?? 0) > 0 ? counted(plan.openedWider, "Rst_WiderFiles", fmtCount(plan.openedWider)) : "";
  const folders = (plan?.openedWiderFolders ?? 0) > 0
    ? counted(plan.openedWiderFolders, "Rst_WiderFolders", fmtCount(plan.openedWiderFolders)) : "";
  return files && folders ? word("Rst_WiderBoth", files, folders) : files || folders;
}

/* The choices a plan's run is armed only once a person has made: each its own checkbox. */
function rstNeeds(plan) {
  const needs = [rstShort(plan) ? "rst-ignore-space" : "", rstWider(plan) ? "rst-ack-wider" : ""].filter(Boolean);
  return needs.length ? ` data-needs="${needs.join(" ")}"` : "";
}

/* What a folder would open wider, and the acknowledgement that goes past it; `arming` as rstPlanDetails takes it. */
function rstWiderChoice(plan, arming) {
  if (!rstWider(plan)) return "";
  // The sentence agrees with all it names, files and folders alike.
  const all = (plan.openedWider ?? 0) + (plan.openedWiderFolders ?? 0);
  return `<div id="rst-wider">
      <ul class="warnings"><li>${esc(counted(all, "Rst_Wider", rstWiderCount(plan)))}</li></ul>
      <label class="check-row"><input type="checkbox" id="rst-ack-wider" ${arming}>
        ${esc(word("Rst_WiderAnyway"))}</label></div>`;
}

/* Whether the person chose to go past the files a folder would open wider. */
function rstAcknowledged() {
  return document.getElementById("rst-ack-wider")?.checked ?? false;
}

/*
 * What a plan says, as the wizard shows it: its figures, the room each volume
 * needs, and what will not come back. A volume short of room arms the run only
 * when the person chooses to go on; `arming` is how its checkbox says so. A
 * resume's plan says how many files its run already landed (ADR-0120).
 * `planned` is the snapshot the plan restores, where the wizard knows it;
 * `offerProven` lets a plan not proven where it reads offer the backup that
 * is (ADR-0199 Amendment 7), which only a fresh plan may: a resume restores
 * what its run began, from the backup it began with.
 */
function rstPlanDetails(plan, arming, planned, offerProven = false) {
  const space = plan.space ?? [];
  return `
    <div class="plan-figures">
      <div class="fig"><b>${fmtCount(plan.files)}</b><span>${esc(word("Rst_FigFiles"))}</span></div>
      ${plan.landed != null ? `<div class="fig" id="rst-landed"><b>${fmtCount(plan.landed)}</b><span>${esc(word("Rst_FigLanded"))}</span></div>` : ""}
      <div class="fig"><b>${fmtBytes(plan.writeBytes ?? plan.bytes)}</b><span>${esc(word("Rst_FigWrite"))}</span></div>
      ${plan.readBytes != null ? `<div class="fig" id="rst-read"><b>${fmtBytes(plan.readBytes)}</b><span>${esc(word("Rst_FigToRead"))}</span></div>` : ""}
      <div class="fig"><b>${fmtCount(plan.missingObjects?.length ?? 0)}</b><span>${esc(word("Rst_FigMissing"))}</span></div>
      <div class="fig"><b>${fmtCount(plan.conflicts ?? 0)}</b><span>${esc(word("Rst_FigConflicts"))}</span></div>
    </div>
    ${rstReadFrom(plan)}
    ${space.length ? `<p class="subtle" id="rst-space">${space.map(need => `<span class="rst-line">${rstNeeded(need)}</span>`).join("<br>")}</p>` : ""}
    ${rstShort(plan) ? `<div id="rst-space-short">
      <ul class="warnings"><li>${esc(word("Rst_Short"))}</li></ul>
      <label class="check-row"><input type="checkbox" id="rst-ignore-space" ${arming}>
        ${esc(word("Rst_ShortAnyway"))}</label></div>` : ""}
    ${rstWiderChoice(plan, arming)}
    ${plan.missingObjects?.length ? `<ul class="warnings"><li>${esc(counted(
      plan.missingObjects.length, "Rst_Missing", fmtCount(plan.missingObjects.length)))}</li></ul>` : ""}
    ${plan.archivedObjects?.length ? `<div id="rst-archived"><ul class="warnings"><li>${esc(counted(
      plan.archivedObjects.length, "Rst_Archived", fmtCount(plan.archivedObjects.length)))}</li></ul>
      <pre class="report">${esc(plan.archivedObjects.slice(0, 20).join("\n"))}</pre></div>` : ""}
    ${plan.earlierVersions?.length ? `<div id="rst-earlier"><ul class="warnings"><li>${esc(counted(
      plan.earlierVersions.length, "Rst_Earlier", fmtCount(plan.earlierVersions.length)))}</li></ul>
      <pre class="report">${plan.earlierVersions.slice(0, 20).map(rstEarlierLine).join("\n")}</pre></div>` : ""}
    ${plan.notProvenAt ? rstNotProven(plan.notProvenAt, planned, offerProven) : ""}
    ${plan.conflictSample?.length ? `<pre class="report">${esc(plan.conflictSample.join("\n"))}</pre>` : ""}
    ${plan.degradations?.length ? `<p class="subtle" id="rst-degradations">${plan.degradations.map(esc).join("<br>")}</p>` : ""}`;
}

/* The room one volume needs, and what it has free, each in its own sentence. */
function rstNeeded(need) {
  const free = esc(need.availableBytes == null ? word("Rst_FreeUnknown") : word("Rst_Free", fmtBytes(need.availableBytes)));
  const size = `<b>${esc(fmtBytes(need.neededBytes))}</b>`;
  const where = `<span class="mono">${esc(need.directory)}</span>`;
  return need.working ? wordHtml("Rst_NeedsWorking", size, where, free) : wordHtml("Rst_NeedsDisk", size, where, free);
}

/*
 * The set's other copies a plan reads around to (contract 1.102, ADR-0075
 * Amendments 1 and 2). The plan names only a copy that serves at least one
 * blob, so what is left of its blob count is what the copy it reads holds;
 * a service older than 1.102 sends neither, and the wizard says nothing.
 */
function rstReadFrom(plan) {
  const copies = plan.readFrom ?? [];
  if (!copies.length || plan.blobs == null) return "";
  const own = plan.blobs - copies.reduce((sum, copy) => sum + copy.blobs, 0);
  // A service before contract 1.103 gives no copy's bytes (Amendment 3).
  const sized = plan.readBytes != null && copies.every(copy => copy.readBytes != null);
  const each = fmtList(copies.map(copy => sized
    ? wordHtml("Rst_ReadsCopySized", esc(fmtCount(copy.blobs)), esc(fmtBytes(copy.readBytes)), `<b>${esc(copy.name)}</b>`)
    : wordHtml("Rst_ReadsCopy", esc(fmtCount(copy.blobs)), `<b>${esc(copy.name)}</b>`)));
  return `<p class="subtle" id="rst-read-from">${sized
    ? countedHtml(plan.blobs, "Rst_ReadsFromSized", esc(fmtCount(own)), esc(fmtCount(plan.blobs)),
      esc(fmtBytes(plan.readBytes - copies.reduce((sum, copy) => sum + copy.readBytes, 0))), esc(fmtBytes(plan.readBytes)), each)
    : countedHtml(plan.blobs, "Rst_ReadsFrom", esc(fmtCount(own)), esc(fmtCount(plan.blobs)), each)}</p>`;
}

/*
 * A plan read through a destination where the backup it restores is not
 * proven (contract 1.93, ADR-0199 Amendment 6), said before the restore and
 * holding nothing back. The check under way there is counted as this
 * backup's only when it is; where the wizard does not know which backup it
 * planned, the backup under check is named instead, never counted as this one.
 */
function rstNotProven(notProven, planned, offerProven) {
  const p = notProven.proof ?? {};
  const name = (id, at) => at == null ? word("Rst_BackupId", id) : word("Rst_BackupOf", fmtWhen(at));
  const proven = p.blobsProven == null || p.blobsLeft == null
    ? null
    : counted(p.blobsProven + p.blobsLeft, "Rst_BlobsOf", fmtCount(p.blobsProven), fmtCount(p.blobsProven + p.blobsLeft));
  let check;
  if (p.provingSnapshotId != null && planned != null && p.provingSnapshotId === planned) {
    check = p.failedBlob != null ? word("Rst_CheckFailed", p.failedBlob)
      : proven != null ? word("Rst_CheckProven", proven) : word("Rst_CheckUnderWay");
  } else if (planned != null || p.provingSnapshotId == null) {
    check = word("Rst_CheckNone");
  } else {
    const under = name(p.provingSnapshotId, p.provingCapturedAt);
    check = proven ? word("Rst_CheckOtherCounted", under, proven) : word("Rst_CheckOther", under);
  }

  const standing = p.provenSnapshotId == null
    ? word("Rst_NoneProven")
    : word("Rst_NewestProven", name(p.provenSnapshotId, p.provenCapturedAt));
  // The newest backup proven there, offered where the source holds it: one
  // the source does not hold cannot be chosen from it.
  const offer = offerProven && p.provenSnapshotId != null && p.provenSnapshotId !== planned
    && W.source?.snapshots?.some(row => row.snapshotId === p.provenSnapshotId);
  return `<div id="rst-not-proven"><ul class="warnings"><li>${esc(word("Rst_NotProven", notProven.destination, check, standing))}</li></ul>
    ${offer ? `<button type="button" class="btn" data-action="rst-use-proven" data-snapshot="${esc(p.provenSnapshotId)}"
      data-destination="${esc(notProven.destination)}">${esc(word("Rst_ChooseInstead", name(p.provenSnapshotId, p.provenCapturedAt)))}</button>` : ""}</div>`;
}

async function rstGateCheck() {
  W.passphrase = document.getElementById("rst-passphrase")?.value ?? W.passphrase;
  if (!W.passphrase) { toast("warn", word("Rst_EnterPassphrase"), { words: true }); return false; }
  const answer = await gateGrants(W.passphrase);
  W.gate = answer.outcome;
  W.gateDetail = answer.detail
    ?? (answer.unanswered ? word("Rst_NotAnswering") : answer.unsaid ? word("Rst_Refused") : null);
  // One sealed grant per set the passphrase opens (ADR-0042): opaque here,
  // opened only by the service; the chosen set's rides the source open at
  // step 2. A passphrase that could not be checked opens nothing.
  W.grants = answer.outcome === "verified" ? answer.grants : null;
  return W.gate === "verified";
}

// What the step on show holds, kept as it stands whichever way the person
// leaves it, so a step come back to shows it again (ADR-0036 Amendment 33).
function rstKeep() {
  if (W.step === 2) {
    W.setName = document.getElementById("rst-set")?.value ?? W.setName;
    const chosen = document.querySelector("input[name=rst-src]:checked")?.value ?? "staging";
    W.destinationName = chosen === "staging" ? null : chosen;
  } else if (W.step === 3) {
    W.date = document.getElementById("rst-date")?.value || W.date;
  } else if (W.step === 5) {
    W.target = document.querySelector("input[name=rst-target]:checked")?.value ?? "folder";
    W.existing = document.querySelector("input[name=rst-existing]:checked")?.value ?? "rename";
    W.output = document.getElementById("rst-output")?.value.trim() ?? "";
  }
}

async function rstOpenSource() {
  rstKeep();
  W.sourceError = null;

  if (W.source) {
    run({ command: "close_restore_source", sourceId: W.source.sourceId });
    W.source = null;
  }

  const grant = W.grants?.[W.sets.find(set => set.name === W.setName)?.id];
  if (!grant) {
    W.sourceError = word("Rst_SetNotOpened", W.setName);
    return false;
  }

  let why = null;
  const result = await run({
    command: "open_restore_source",
    setName: W.setName,
    destinationName: W.destinationName,
    envelope: grant,
  }, { errToast: word("Rst_WouldNotOpen"), refused: reason => { why = reason; } });
  if (result?.result !== "restore_source") {
    W.sourceError = why ? word("Rst_WouldNotOpenBecause", why) : word("Rst_WouldNotOpenUnsaid");
    return false;
  }

  W.source = result;
  W.snapshot = null;
  W.tree = new Map();
  W.open = new Set([""]);
  W.marks = new Map();
  return true;
}

const rstActions = {
  async continue1() {
    if (!await rstGateCheck()) { rstRender(); return; }
    // The wizard fetches its own data: S.sets/S.destinations belong to
    // other views and may be stale or empty.
    const [sets, dests] = await Promise.all([
      run({ command: "list_backup_sets" }),
      run({ command: "list_destinations" }),
    ]);
    W.sets = sets?.result === "backup_sets" ? sets.sets : [];
    W.dests = dests?.result === "destinations" ? dests.destinations : [];
    if (W.sets.length === 0) { toast("warn", word("Rst_NoSets"), { words: true }); return; }
    if (W.kept) {
      const set = W.sets.find(candidate => candidate.id === W.kept.setId);
      if (!set) {
        toast("warn", word("Rst_KeptSetGone"), { words: true });
        return;
      }
      W.setName = set.name;
    } else if (W.resume) {
      if (!W.sets.some(candidate => candidate.name === W.resume.set)) {
        toast("warn", word("Rst_ResumeSetGone", W.resume.set ?? word("Rst_UnknownSet")), { words: true });
        return;
      }
      W.setName = W.resume.set;
    } else if (W.prefill && W.setName === null) {
      const row = S.snapshots.find(candidate => candidate.snapshotId === W.prefill.snapshotId);
      const set = row ? W.sets.find(candidate => candidate.id === row.backupSetId) : null;
      W.setName = set?.name ?? W.sets[0].name;
    } else {
      W.setName ??= W.sets[0].name;
    }
    W.step = 2;
    rstRender();
  },

  async continue2() {
    if (!await rstOpenSource()) { rstRender(); return; }
    if (W.kept) {
      if (!W.source.snapshots.some(row => row.snapshotId === W.kept.run.snapshotId)) {
        W.sourceError = word("Rst_NotHeldPlan");
        rstRender();
        return;
      }
      W.step = 6;
      W.result = null;
      W.held = null;
      W.heldFailed = false;
      rstRender();
      let why = "";
      const held = await keptPlanPost(
        "/api/restore-plan-held", { text: W.kept.text, source: W.source.sourceId }, reason => { why = reason; });
      if (!W || W.step !== 6) return;
      if (held) W.held = held;
      else W.heldFailed = why;
      rstRender();
      return;
    }
    if (W.resume) {
      if (!W.source.snapshots.some(row => row.snapshotId === W.resume.snapshotId)) {
        W.sourceError = word("Rst_NotHeldRun");
        rstRender();
        return;
      }
      W.step = 6;
      W.result = null;
      W.resumePlan = null;
      W.resumePlanFailed = false;
      rstRender();

      // Planned by the run's name alone, as the service will resume it.
      const plan = await run(
        { command: "plan_resume_restore", run: W.resume.run, source: W.source.sourceId },
        { errToast: word("Rst_ResumeNotPlannedToast") });
      if (!W || W.step !== 6 || W.result) return;
      if (plan?.result === "restore_plan") W.resumePlan = plan;
      else W.resumePlanFailed = true;
      rstRender();
      return;
    }
    if (W.source.snapshots.length === 0) {
      W.sourceError = word("Rst_NoBackups");
      rstRender();
      return;
    }
    // The backup the wizard was opened on names the day first shown; once
    // shown, the day is the person's.
    if (W.prefill && !W.dateShown && W.source.snapshots.some(row => row.snapshotId === W.prefill.snapshotId)) {
      W.date = new Date(Number(
        W.source.snapshots.find(row => row.snapshotId === W.prefill.snapshotId).capturedAt))
        .toISOString().slice(0, 10);
    }
    W.dateShown = true;
    W.step = 3;
    rstRender();
  },

  continue3() {
    rstKeep();
    const resolved = rstResolveSnapshot();
    if (!resolved) { rstRender(); return; }
    if (W.snapshot?.snapshotId !== resolved.snapshotId) {
      W.snapshot = resolved;
      W.provenAt = null;
      W.tree = new Map();
      W.open = new Set([""]);
      W.marks = new Map();
      if (W.prefill?.path && W.prefill.snapshotId === resolved.snapshotId) {
        W.marks.set(W.prefill.path, "on");
      }
    }
    W.step = 4;
    rstRender();
  },

  continue4() {
    if (rstCompile().length === 0) { toast("warn", word("Rst_TickOne"), { words: true }); return; }
    W.step = 5;
    rstRender();
  },

  async continue5() {
    rstKeep();
    if (W.target === "folder" && !W.output) {
      toast("warn", word("Rst_ChooseOutput"), { words: true });
      return;
    }
    W.step = 6;
    W.plan = null;
    W.planFailed = false;
    W.result = null;
    rstRender();

    // Asked with the run's shape, so the plan measures the room where the
    // run will write (FR-RST-003).
    const plan = await run(rstPlanRequest(), { errToast: word("Rst_PlanRefused") });
    if (!W || W.step !== 6) return;
    if (plan?.result === "restore_plan") {
      W.plan = plan;
      rstRender();
      // The typed word gates the button; re-enable path is the input event.
      document.getElementById("confirm-word")?.focus();
    } else {
      W.planFailed = true;
      rstRender();
    }
  },
};

Object.assign(actions, {
  // The newest backup proven where the plan reads, chosen in place of one
  // that is not (ADR-0199 Amendment 7): back at the files, with what was
  // ticked kept, so the person sees what this backup holds of it before it
  // is planned. Its date is the day it was taken, here.
  "rst-use-proven"(el) {
    const proven = W.source.snapshots.find(row => row.snapshotId === el.dataset.snapshot);
    if (!proven) return;
    const taken = new Date(Number(proven.capturedAt));
    W.date = `${taken.getFullYear()}-${String(taken.getMonth() + 1).padStart(2, "0")}-${String(taken.getDate()).padStart(2, "0")}`;
    W.snapshot = proven;
    W.provenAt = el.dataset.destination;
    W.tree = new Map();
    W.open = new Set([""]);
    W.plan = null;
    W.planFailed = false;
    W.result = null;
    W.step = 4;
    rstRender();
  },

  "rst-back"() {
    rstKeep();
    // A resume chooses no date, files or target, so it goes back to its source.
    W.step = (W.resume || W.kept) && W.step === 6 ? 2 : Math.max(1, W.step - 1);
    W.result = null;
    rstRender();
  },

  async "rst-continue"(el) {
    await withBusy(el, async () => {
      await rstActions[`continue${W.step}`]();
    });
  },

  "rst-open"(el) {
    const path = el.dataset.path;
    if (W.open.has(path)) W.open.delete(path);
    else W.open.add(path);
    rstRender();
  },

  async "rst-run"(el) {
    await withBusy(el, async () => {
      await rstRunRestore(
        {
          ignoreFreeSpace: document.getElementById("rst-ignore-space")?.checked ?? false,
          acknowledgeWiderAccess: rstAcknowledged(),
        },
        word("Rst_RestoreRefused"));
    });
  },

  // The plan kept as the file restore --export writes (ADR-0113): asked of
  // the service again through this console's own endpoint, which answers in
  // the contract's words, and saved where this browser's person chooses. The
  // service writes no file, and neither does the console.
  async "rst-keep-plan"(el) {
    await withBusy(el, async () => {
      let response;
      try {
        response = await fetch("/api/restore-plan-file", {
          method: "POST",
          headers: session
            ? { "Content-Type": "application/json", "Authorization": "Bearer " + token, "X-FallbackPlan-Session": session }
            : { "Content-Type": "application/json", "Authorization": "Bearer " + token },
          body: JSON.stringify(rstPlanRequest()),
        });
      } catch {
        toast("warn", word("Rst_ConsoleStopped"), { words: true });
        return;
      }
      const named = /filename="([^"]+)"/.exec(response.headers.get("Content-Disposition") ?? "");
      if (!response.ok || !named) {
        const body = await safeJson(response);
        toast("bad", body?.message || word("Rst_PlanNotKept"), { words: !body?.message || answersInWords() });
        return;
      }
      const url = URL.createObjectURL(await response.blob());
      const link = document.createElement("a");
      link.href = url;
      link.download = named[1];
      document.body.appendChild(link);
      link.click();
      link.remove();
      setTimeout(() => URL.revokeObjectURL(url), 1000);
      toast("ok", word("Rst_PlanKept", named[1]), { words: true });
    });
  },

  // Restoring what is left of a result is planned first, by the run's
  // name, as the service will resume it (ADR-0123).
  async "rst-resume"(el) {
    await withBusy(el, async () => {
      const name = W.result.run;
      W.resumeOffer = { run: name, plan: null, failed: false };
      rstRender();
      const plan = await run(
        { command: "plan_resume_restore", run: name, source: W.source.sourceId },
        { errToast: word("Rst_ResumeNotPlannedToast") });
      if (!W || W.resumeOffer?.run !== name) return;
      if (plan?.result === "restore_plan") W.resumeOffer.plan = plan;
      else W.resumeOffer.failed = true;
      rstRender();
    });
  },

  // The run again, as it was confirmed, naming the run it continues
  // (ADR-0110): what already landed is left, and the rest restored.
  async "rst-resume-confirm"(el) {
    await withBusy(el, async () => {
      const name = W.resumeOffer.run;
      const ignoreFreeSpace = document.getElementById("rst-ignore-space")?.checked ?? false;
      const acknowledgeWiderAccess = rstAcknowledged();
      W.resumeOffer = null;
      if (W.resume) await rstResumeRun(name, ignoreFreeSpace, acknowledgeWiderAccess);
      else if (W.kept) await rstRunKept({ resume: name, ignoreFreeSpace, acknowledgeWiderAccess }, word("Rst_ResumeRefused"));
      else await rstRunRestore({ resume: name, ignoreFreeSpace, acknowledgeWiderAccess }, word("Rst_ResumeRefused"));
    });
  },

  async "rst-kept-go"(el) {
    await withBusy(el, async () => {
      await rstRunKept(
        {
          ignoreFreeSpace: document.getElementById("rst-ignore-space")?.checked ?? false,
          acknowledgeWiderAccess: rstAcknowledged(),
        },
        word("Rst_RestoreRefused"));
    });
  },

  async "rst-resume-go"(el) {
    await withBusy(el, async () => {
      await rstResumeRun(
        W.resume.run, document.getElementById("rst-ignore-space")?.checked ?? false, rstAcknowledged());
    });
  },
});

/* The run a kept plan was kept for, asked exactly as it was kept (ADR-0118). */
async function rstRunKept(extra, refused) {
  const runShape = W.kept.run;
  const result = await run({
    command: "run_restore",
    snapshotId: runShape.snapshotId,
    path: runShape.path,
    paths: runShape.paths,
    outputDirectory: runShape.outputDirectory ?? "",
    source: W.source.sourceId,
    target: runShape.target,
    existing: runShape.existing,
    inPlace: runShape.inPlace,
    ...extra,
  }, { errToast: refused });
  if (result?.result === "restore") {
    W.result = result;
    rstRender();
    refreshJobs();
    refreshSnapshots();
  }
}

/* A run left unfinished, asked again by the service by its name alone (ADR-0116). */
async function rstResumeRun(name, ignoreFreeSpace, acknowledgeWiderAccess) {
  const result = await run(
    { command: "resume_restore", run: name, source: W.source.sourceId, ignoreFreeSpace, acknowledgeWiderAccess },
    { errToast: word("Rst_ResumeRefused") });
  if (result?.result === "restore") {
    W.result = result;
    rstRender();
    refreshJobs();
    refreshSnapshots();
  }
}

/* The plan of the run the wizard is about to confirm, as the service is asked it. */
function rstPlanRequest() {
  return {
    command: "plan_restore",
    snapshotId: W.snapshot.snapshotId,
    path: null,
    source: W.source.sourceId,
    paths: rstCompile(),
    outputDirectory: W.target === "original" ? "" : W.output,
    target: W.target,
    existing: W.existing,
    inPlace: true,
  };
}

/* The restore the wizard confirmed, with what this asking adds to it. */
async function rstRunRestore(extra, refused) {
  const result = await run({
    command: "run_restore",
    snapshotId: W.snapshot.snapshotId,
    path: null,
    outputDirectory: W.target === "original" ? "" : W.output,
    source: W.source.sourceId,
    paths: rstCompile(),
    target: W.target,
    existing: W.existing,
    inPlace: true,
    ...extra,
  }, { errToast: refused });
  if (result?.result === "restore") {
    W.result = result;
    rstRender();
    refreshJobs();
  }
}

/* ---------------------------------------------------------------- what stays over the page */
//
// The top bar and the banner saying the service stopped answering stay at the
// top as the page scrolls under them, the toasts stay at the bottom, and a
// folder picker's heading stays over its list. A control the keyboard moves to
// is scrolled only just into view, so it can land entirely behind one of them
// (WCAG 2.4.11). The page and each picker leave that much room as they scroll,
// measured as drawn, since each grows with its words and the window's width;
// the banner is held just under the bar, which wraps in a narrow window.

const TOAST_INSET = 18;
const overlays = new ResizeObserver(() => leaveRoomForOverlays());

function leaveRoomForOverlays() {
  const root = document.documentElement;
  const bar = document.querySelector(".topbar");
  const banner = document.getElementById("stale-banner");
  const toasts = document.getElementById("toasts");
  const above = (bar?.offsetHeight ?? 0) + (banner && !banner.hidden ? banner.offsetHeight : 0);
  const below = toasts?.childElementCount ? toasts.offsetHeight + TOAST_INSET : 0;
  root.style.setProperty("--bar-height", `${bar?.offsetHeight ?? 0}px`);
  root.style.setProperty("--room-above", `${above}px`);
  root.style.setProperty("--room-below", `${below}px`);
  for (const picker of document.querySelectorAll(".picker")) {
    picker.style.scrollPaddingTop = `${picker.querySelector(".picker-head")?.offsetHeight ?? 0}px`;
  }
  // A toast or the banner arriving over the control that has focus would hide
  // it until the keyboard next moves, so the page brings it clear of them. A
  // control a person has scrolled out of view is left where they put it.
  const focused = document.activeElement;
  const box = focused?.getBoundingClientRect();
  if (box && box.bottom > 0 && box.top < root.clientHeight) focused.scrollIntoView({ block: "nearest" });
}

/* ---------------------------------------------------------------- toast */

// A message already showing is shown once, for as long as it keeps coming,
// and counts how many times it came: copies stacked over the page would hide
// what is under them, and a count that changes is still announced, where a
// message left as it was would be heard once however often it came.
//
// A message stays until the person lets it go, by a control of its own: one
// taken away on a timer is gone before a person who reads slowly, or is
// looking elsewhere, has read it (WCAG 2.2.1, ADR-0036 Amendment 31).
const toastHost = document.getElementById("toasts");
let toastsMade = 0;

// A toast is marked whole where all of it is in the words' language: one said
// from them, and one wholly an answer from a service that answers in them. One
// wholly an older service's words marks only the parts the page says of every
// toast, its count and its Dismiss (ADR-0238 §4).
function toast(kind, text, { words = answersInWords() } = {}) {
  let el = [...toastHost.children].find(shown => shown.classList.contains(kind) && shown.dataset.text === text);
  if (el) {
    const times = Number(el.dataset.times) + 1;
    el.dataset.times = String(times);
    const said = el.querySelector(".toast-text");
    let count = said.querySelector(".toast-times");
    if (!count) {
      count = document.createElement("span");
      count.className = "toast-times";
      if (!words) markInWords(count);
      said.append(" ", count);
    }
    count.textContent = counted(times, "Toast_Times", times);
  } else {
    el = document.createElement("div");
    el.className = "toast " + kind;
    if (words) markInWords(el);
    el.dataset.text = text;
    el.dataset.times = "1";
    const said = document.createElement("span");
    said.className = "toast-text";
    said.id = `toast-${++toastsMade}`;
    said.textContent = text;
    const letGo = document.createElement("button");
    letGo.type = "button";
    letGo.className = "btn small toast-dismiss";
    letGo.dataset.action = "toast-dismiss";
    letGo.textContent = word("Toast_Dismiss");
    if (!words) markInWords(letGo);
    letGo.setAttribute("aria-describedby", said.id);
    el.append(said, letGo);
    toastHost.appendChild(el);
  }
  placeToasts();
}

// A modal dialog leaves everything outside it inert, so toasts it covers
// could be neither reached nor let go: while a dialog is open they sit in it,
// and when it closes they go back to the page.
function placeToasts() {
  const home = dialog.open ? dialog : document.body;
  if (toastHost.parentElement !== home) home.append(toastHost);
  if (toastHost.childElementCount === 0) {
    try { toastHost.hidePopover?.(); } catch { /* already hidden */ }
    return;
  }
  // showModal() puts the dialog in the top layer, above any z-index; the
  // host joins it as a popover — promoted later, so painted above.
  try {
    if (toastHost.showPopover && !toastHost.matches(":popover-open")) toastHost.showPopover();
  } catch { /* older engine: the host stays a normal fixed element */ }
}

function letToastGo(shown) {
  const neighbour = shown.nextElementSibling ?? shown.previousElementSibling;
  const hadFocus = shown.contains(document.activeElement);
  shown.remove();
  placeToasts();
  if (!hadFocus) return;
  const next = neighbour?.querySelector(".toast-dismiss");
  if (next) next.focus();
  else regainFocus();
}

/* ---------------------------------------------------------------- wiring */

function boot() {
  trace("boot", { assetVersion: CONSOLE_ASSET_VERSION, hash: location.hash, hasToken: !!token });
  // Theme: system by default; the toggle pins an explicit choice.
  const savedTheme = localStorage.getItem("fbp-theme");
  if (savedTheme) document.documentElement.dataset.theme = savedTheme;
  document.getElementById("theme-toggle").addEventListener("click", () => {
    const current = document.documentElement.dataset.theme
      ?? (matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light");
    const next = current === "dark" ? "light" : "dark";
    document.documentElement.dataset.theme = next;
    localStorage.setItem("fbp-theme", next);
  });

  document.addEventListener("focusin", rememberFocus);
  document.addEventListener("pointerdown", forgetFocus);

  document.addEventListener("click", event => {
    const row = event.target.closest("[data-action-row]");
    if (row && !event.target.closest("button")) {
      actions[row.dataset.actionRow]?.(row);
      return;
    }
    const el = event.target.closest("[data-action]");
    if (!el) return;
    if (el.dataset.action.startsWith("setup-")) {
      // A setup control with no ceremony state behind it is the silent-inert
      // failure this page has been stranded on before — it gets a trace line.
      if (U) setupActions[el.dataset.action]?.(el);
      else trace("click", `setup action ${el.dataset.action} ignored — no ceremony state`);
      return;
    }
    actions[el.dataset.action]?.(el, event);
  });

  document.addEventListener("input", event => {
    // First-run setup owns the page when it is showing, so its fields are
    // matched before anything else looks at the event.
    const setupField = event.target.closest("[data-action-input^='setup-']");
    if (setupField) {
      if (U) setupActions[setupField.dataset.actionInput]?.(setupField);
      else trace("input", `setup input ${setupField.dataset.actionInput} ignored — no ceremony state`);
      return;
    }

    // A field a confirmation also needs re-judges that confirmation as it is
    // typed in, whichever of the two is filled last.
    const arming = event.target.closest("[data-arms]");
    const el = arming
      ? document.getElementById(arming.dataset.arms)
      : event.target.closest("[data-action-input='confirm-word']");
    if (!el) return;
    const go = document.getElementById(el.dataset.enables);
    const given = (el.dataset.needs ?? "").split(" ").filter(Boolean).every(id => {
      const needed = document.getElementById(id);
      return needed === null || (needed.type === "checkbox" ? needed.checked : Boolean(needed.value));
    });
    if (go) go.disabled = el.value.trim().toLowerCase() !== el.dataset.word || !given;
  });

  document.addEventListener("change", event => {
    if (event.target.matches("[data-action-change^='setup-']")) {
      if (U) setupActions[event.target.dataset.actionChange]?.(event.target);
      else trace("change", `setup control ${event.target.dataset.actionChange} ignored — no ceremony state`);
      return;
    }

    if (event.target.matches("[data-action-change='filter-snapshots']")) {
      S.snapshotFilter = event.target.value;
      renderSnapshots();
    }

    if (event.target.matches("[data-action-change='kept-plan-chosen']")) {
      keptPlanChosen(event.target);
      return;
    }

    // A resume that will not fit, or that a folder would open files wider
    // in, is asked only once the person has made every choice it needs.
    if (W && event.target.matches("[data-action-change='rst-resume-arm']")) {
      const button = event.target.dataset.armsButton ?? "rst-resume-go";
      const go = document.getElementById(button);
      if (go) {
        go.disabled = [...document.querySelectorAll("[data-action-change='rst-resume-arm']")]
          .some(box => (box.dataset.armsButton ?? "rst-resume-go") === button && !box.checked);
      }
      return;
    }

    // The restore wizard's file picker, before the set-editor guard below —
    // the two trees are separate state machines behind one delegated
    // listener.
    if (W && event.target.matches("[data-rst-mark]")) {
      rstToggle(event.target.dataset.rstMark);
      return;
    }

    // The set editor's live pieces: selection checkboxes update marks,
    // schedule edits refresh the preview, destination toggles reshape the
    // checklist.
    if (!E || !event.target.closest("#set-editor")) return;
    if (event.target.matches("[data-mark-path]")) {
      toggleMark(event.target.dataset.markPath);
      return;
    }
    if (event.target.matches("[name=sched-mode], #sched-n, #sched-unit, #sched-time, [name=fw-mode], #fw-n, #fw-unit, #fw-time")) {
      validateDraftSoon();
    }
    if (event.target.matches("#set-capture-volume-snapshot")) {
      validateDraftSoon(); // what the setting would give each root
    }
    if (event.target.matches("[data-dest-check]")) {
      const name = event.target.dataset.destCheck;
      if (event.target.checked) E.destinations.add(name);
      else { E.destinations.delete(name); delete E.overrides[name]; }
      rerenderDestChoices();
      validateDraftSoon(); // where the set would be durable, and whether the save would refuse the choice
    }
    if (event.target.matches("[data-ovr-check]")) {
      const name = event.target.dataset.ovrCheck;
      if (event.target.checked) E.overrides[name] = E.overrides[name] ?? {};
      else delete E.overrides[name];
      rerenderDestChoices();
    }
  });

  document.addEventListener("keydown", event => {
    if (event.key === "Enter" && event.target.matches("#rule-new")) {
      event.preventDefault();
      actions["rule-add-raw"]();
    }
  });

  document.addEventListener("input", event => {
    if (E && event.target.matches("#sched-n, #sched-time, #fw-n, #fw-time")) validateDraftSoon();
  });

  for (const overlay of [document.querySelector(".topbar"), document.getElementById("stale-banner"), document.getElementById("toasts")]) {
    if (overlay) overlays.observe(overlay);
  }

  window.addEventListener("hashchange", route);
  route();
  renderConn();
  refreshAll();
  connectEvents();

  // The data pollers pause while sign-in (or setup) stands in place of the
  // views: every one of these commands would be refused for want of a
  // session, and a poll that can only be refused is traffic without
  // information. The describe poll below is the signed-out heartbeat — it is
  // answered without a session, and it is how the page notices the service
  // going away or its setup state changing while somebody is not signed in.
  const signedOut = () => S.signInRequired || S.setupRequired;
  // Held figures stay as they are: a person who holds them still asked for
  // nothing to change of itself (WCAG 2.2.2, ADR-0036 Amendment 42).
  setInterval(() => { if (!document.hidden && !signedOut() && !S.updatesHeld) refreshStatus(); }, 5000);
  setInterval(() => { if (!document.hidden && !signedOut() && !S.updatesHeld) refreshJobs(); }, 3000);
  setInterval(() => { if (!document.hidden && !signedOut() && !S.updatesHeld) { refreshSets(); refreshSnapshots(); } }, 30000);
  setInterval(() => { if (!document.hidden && signedOut()) refreshDesc(); }, 30000);
  setInterval(() => { if (!S.connected && !S.updatesHeld) renderConn(); }, 10000); // keep the age fresh
  for (const type of ["keydown", "pointerdown"]) {
    document.addEventListener(type, () => { lastInput = Date.now(); }, { capture: true, passive: true });
  }
  setInterval(touchHeldSources, HELD_SOURCE_TOUCH_MS);
  setInterval(renewSession, HELD_SOURCE_TOUCH_MS);
  document.addEventListener("visibilitychange", applyVisibility);
}

/* ---------------------------------------------------------------- entry */
// Last, after every module-level binding above exists: boot reaches all of
// them, and a call from the top of the file lands in the temporal dead zone.

// The gate that asks for the key is the page's as much as the views are, and
// is shown without the boot that draws them.
fillWords();
if (!token) {
  gateEl.hidden = false;
  titlePage();
} else {
  appEl.hidden = false;
  boot();
}
