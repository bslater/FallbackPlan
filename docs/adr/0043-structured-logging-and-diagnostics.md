# ADR-0043 — Structured logging: abstractions in the libraries, sinks in the hosts, redaction by type

**Status:** Accepted · **Date:** 2026-08 · **Satisfies:** [NFR-OPS-007](../requirements/non-functional.md), [FR-SVC-010](../requirements/functional.md) · **Related:** [ADR-0027](0027-services-scheduling-status-telemetry.md), [ADR-0031](0031-exception-messages-are-resources.md), [ADR-0033](0033-hosting-under-an-os-service-manager.md), [architecture 10](../architecture/10-observability.md)

---

## Context

FallbackPlan had no logging. Not "thin logging" — none. A survey of all
twenty-four source projects found no `ILogger`, no `Debug.WriteLine`, no
`EventSource`, and no log file anywhere on disk. What stood in for it were two
untyped delegates in the Agent: `ServiceOptions.Log`, an
`Action<string, Exception?>` with exactly one consumer, and an
`Action<string>` threaded into the listeners with eleven call sites in
`RemoteServiceListener` and a handful elsewhere. Both wrote a bare local
timestamp and a sentence to a `TextWriter` that, outside a foreground run,
went nowhere.

That was defensible for a long time and stopped being so. Three channels
already answer the questions an *operator* asks — Status says what state a set
is in, Progress says what a running job is doing, Notices say what needs a
person — and [10 §3.1](../architecture/10-observability.md#31-how-a-client-learns-any-of-this)
holds them deliberately apart. None of them answers the question an *engineer*
asks after the fact: why did this blob get skipped, why did dedup stop
reusing, why did the resume restart. That question is asked at a distance,
usually days later, usually by someone who cannot reproduce the machine. The
answer has to have been written down at the time.

The absence also had a cost the codebase was already paying. Diagnostic detail
that had nowhere to go was either dropped or smuggled into an exception
message, which is why several refusals carry a paragraph of context that a
`Debug`-level line should have carried instead.

## Decision

**Every library takes `ILogger`; the hosts own the sinks; redaction is by
declared type at the boundary the record crosses.**

### 1 Abstractions in the libraries, providers in one place

Libraries reference `Microsoft.Extensions.Logging.Abstractions` and nothing
else. The concrete `LoggerFactory` and the sinks live in a new
`FallbackPlan.Diagnostics`, referenced only by the Agent and the CLI.

This is [ADR-0027 §3](0027-services-scheduling-status-telemetry.md)'s rule
applied to a second signal. That decision put metrics and tracing on the in-box
`Meter` and `ActivitySource` and refused to vendor an exporter, because "a
collector stack is not something to vendor as a side effect of a scheduling
commit". The same reasoning holds here: `ILogger` is the interface every .NET
consumer already speaks, and where the bytes land is the host's business. No
provider package and no third-party sink enters the tree.

`Microsoft.Extensions.Logging.Abstractions` reaches `Repository.Format`, and
`Repository.Format`'s closure is the standalone recovery tool's closure, so
[ADR-0019](0019-third-party-dependency-policy.md) applies at its
format-critical bar. It clears it: managed-only, no native dependency (gate 2),
no algorithm surface (gate 4), MIT and therefore compatible with every ADR-0001
option (gate 5), and it reimplements no platform primitive that we would
otherwise call (gate 1) — it *is* the platform's interface for this. Gate 3 is
not engaged; the package touches no encoding. The recovery tool gains one
managed assembly and keeps its property of running on a clean machine.

A project-file canary in `DependencyRuleTests` pins the concrete
`Microsoft.Extensions.Logging` package to `FallbackPlan.Diagnostics`, the same
way `RecurrenceEngine_ProjectFileCanary_StaysInApplication` pins the recurrence
engine to `Application`. Without it, "abstractions only" is a sentence in a
document rather than a property of the build.

### 2 An optional parameter, defaulting to `NullLogger`

Constructors and static factories gain a trailing `ILogger? logger = null`,
stored as `logger ?? NullLogger.Instance`.

The alternative — a required parameter — is cleaner in the abstract and was
rejected on arithmetic. It is a breaking change to several hundred call sites
and most of a 1,731-test suite, and the diff would bury the logging it exists
to add. There is also no container to lean on: composition here is manual
constructor wiring by design, and [ADR-0033](0033-hosting-under-an-os-service-manager.md)
rejected the Generic Host outright.

A logger that is absent is `NullLogger.Instance`, never `null`, so no call site
needs a guard and no hot path pays for a branch it did not ask for.

### 3 `[LoggerMessage]` partials, and templates are not resources

Every call site is a source-generated `[LoggerMessage]` partial method,
collected in one `Log.cs` per project. This is not a preference. With
`AnalysisLevel=latest-recommended` and `TreatWarningsAsErrors=true`, **CA1848**
(use the LoggerMessage delegates), **CA2254** (template must be a static
expression), **CA1727** (PascalCase placeholders) and **CA2017** (argument
count) are all errors; `logger.LogInformation($"…")` does not compile in this
repository.

The constraint is welcome. Source-generated logging allocates nothing when the
level is disabled, and it forces every message to carry a **stable `EventId`**
— which is what makes a log greppable by a person who has the number from a bug
report and not the sentence.

**Log templates stay as literals and do not go through resx.**
[ADR-0031](0031-exception-messages-are-resources.md) left this open, listing
"log and telemetry text" among the messages it did not cover and calling the
question "a separate decision, not an oversight". This is that decision.
Exception messages are the product's voice at the worst moment and belong in
the reader's language; a log line is a diagnostic record read by an engineer
alongside the specification, and translating it would make it *harder* to
correlate across machines and reports. CA2254 requires a compile-time constant
template in any case. Exception messages keep using resx exactly as before.

`EventId` ranges are allocated per project and asserted unique by test:

| Range | Projects |
|-------|----------|
| 1000–1099 | `Domain` |
| 1100–1299 | `Repository.Format` |
| 1300–1399 | `Repository.Crypto` |
| 1400–1999 | `Repository.Segmentation`, `.Packing`, `.Index`, `.Catalogue` |
| 2000–2499 | `Repository` |
| 2500–2799 | `Storage.*`, `Filesystem.*` |
| 2800–3199 | `Restore`, `Retention`, `Replication`, `Recovery` |
| 3200–3399 | `Protocol` (3300–3399 were the platform keystore's, retired with it — amended 2026-09, [ADR-0028 §9](0028-service-boundary-and-deployment-topologies.md)) |
| 3400–3599 | `Application` |
| 3600–3699 | `Api` transport |
| 3700–3999 | `Agent` |
| 4000–4199 | `Cli`, `Web` |

> **2026-12 ([ADR-0072 Amendment 5](0072-snapshot-based-capture.md#amendment-5-2026-12--the-helpers-service-definitions-and-its-log)).** 4200–4299 is the snapshot helper's, after the hosts', held unique and in range by `ArchitectureTests/LoggingShapeTests` as every other's is. The helper references nothing of `FallbackPlan.Diagnostics`, so its sink is its own: one line a record, the service's own line less the sequence, written to its output for the service manager to keep.

### 4 Redaction by declared type, applied where the record crosses a boundary

> **Amended (2026-10) by [ADR-0081](0081-diagnostic-bundle.md):** the redacted
> rendering below was fail-open. A value no type classified, an exception's
> message above all, crossed as written, and on a real filesystem that message
> repeats the path a `LogPath` hole had just hashed. It is now fail-closed: a
> value crosses only when its declared type clears it, a `LogLabel` vouches
> for words safe everywhere, and a diagnostic bundle opted in to paths renders
> in a third mode. See [the amendment](#amendment-2026-10-the-redacted-rendering-withholds-what-no-type-declares).

[Specification 03 §8](../../specifications/repository-format/03-keys.md) is a
MUST: no passphrase, KEK, master key, derived key or blob key in any log, and
redaction **by declared type rather than by string matching**, so a new
secret-bearing field is protected by construction. The idiom already exists —
`Passphrase.ToString()` returns `"passphrase(redacted)"`, and so do `Kek`,
`RepositoryWriteCredential`, `RepositoryReadAuthority`, `KeyBundle` and
`ContentId`. `[LoggerMessage]` calls `ToString()` on `object` holes, so those
six types are already safe wherever they appear. Nothing about them changes.

Paths are the harder half, because they are simultaneously the most useful
thing a log can say and, as
[10 §4](../architecture/10-observability.md#4-diagnostics) puts it, the thing
that "frequently reveal[s] more about a person than file contents do".

The resolution is that **sensitivity is a property of the type and the policy
is a property of the destination**. A captured `LogRecord` keeps its structured
state — event id, level, category, template, name/value pairs — rather than a
rendered string, and rendering happens once per consumer:

- The **on-disk local log** renders plaintext. It sits inside the trust
  boundary, in a state directory only the service account may read, on the
  machine that already holds the files themselves.
- **Anything crossing the boundary** — the client diagnostics feed, an exported
  bundle — renders redacted. A value is redacted when its declared type
  implements `IRedactedValue`: `LogPath` becomes `path#<8 hex>` with the
  extension kept, and the correlatable identifiers (`RepositoryId`,
  `ObjectId`, `BlobId`, `WriterId`, `StoreBlobKey`, `KeyId`, `DeltaId`,
  `CheckpointId`) shorten to a stable prefix. Lines still correlate with each
  other; they no longer name anybody's files.

A hash rather than an elision is deliberate: "the same file failed twice" and
"two different files failed" are different bugs, and an operator reading a
redacted feed still has to be able to tell them apart.

This satisfies NFR-PRIV-003 for anything that leaves, and it is enforced the
way the telemetry allowlist is enforced — by a test that drives a full publish
and restore through a recording logger and asserts that no secret-bearing value
and no plaintext path survives the redacted rendering.

**Telemetry is untouched.** `EngineDiagnostics.AllowedAttributes` and the
ADR-0027 §3 instrument table stay exactly as they are. Logs are a different
channel with different rules, and [10 §3.1](../architecture/10-observability.md#31-how-a-client-learns-any-of-this)
already names conflating them as "how a path ends up in a metrics backend".

### 5 Levels, and what logging is not for

`Trace` is per-record and per-segment detail. `Debug` is per-file and per-blob
steps, resume decisions, discard reasons. `Information` is lifecycle: a job
started, a snapshot published, a set adopted. `Warning` is degraded and
continuing. `Error` is the operation failed. `Critical` is the service cannot
continue. Density is tiered by layer — the engine and the hosts log richly, the
codecs in `Repository.Format` log at `Trace` only, so the recovery tool stays
quiet on a machine where quiet is the point.

**Logging does not become a fourth operator channel.** Status, Progress and
Notices keep their jobs unchanged. 10 §3.1 says of a notice that "it is not a
log line — a log line is what nobody reads until afterwards", and that remains
exactly the distinction: anything a person must act on is still a notice, and
adding a log line is never the fix for a missing one.

### 6 The level is configurable, and diagnostics reach a client

The effective level comes from, in order: a `--log-level` flag, the
environment, the `logging` section of `config.json` (schema 4), then
`Information`. It is also changeable at runtime over the command contract,
because the level a machine needs is only ever known once it has already
misbehaved, and asking someone to restart the service to find out why it
crashed is asking them to destroy the evidence.

Contract 1.15 adds `get_diagnostics`, `set_log_level` and a **paginated**
`read_log` — paginated because `FrameCodec` caps a frame at 8 MiB and "send me
everything" is not a thing a log reader may ask. Records are served from a
bounded in-memory ring buffer with a monotonic sequence, modelled on
`ProgressHub`, whose drop-oldest-with-sequence design exists precisely so a
client can detect that it missed something. The service never hands a client a
file path: [T-16](../threat-model.md) holds that it "exposes no raw filesystem
access to clients", and a log reader is not the place to make an exception.

**Local callers get everything; paired remote callers get a redacted,
read-only view.** Remote clients are already confined — file content is
withheld from them by default (FR-SVC-005) — and a log is closer to file
content than it looks, since it is largely a list of the names of the files a
person owns. A remote caller may read redacted records and see the effective
level; `set_log_level` from the remote binding is refused. Since one
`ServiceCommandHandler` instance serves both bindings, caller scope arrives as
a per-session decorator rather than as a change to the contract interface.

## Consequences

**Positive**

- A failure on a machine nobody can reach now leaves evidence. That was the
  whole point, and it was previously not true in any form.
- Stable event ids make a log correlatable across versions and greppable from a
  bug report that quotes a number rather than a sentence.
- Redaction is a property of a type, so a new secret or a new path-bearing
  field is protected the moment it is declared, without anyone remembering a
  filter list — which is what NFR-SEC-006 asks for and what string matching
  cannot deliver.
- Diagnostic detail that had been inflating exception messages has somewhere
  better to go.

**Negative**

- One package now reaches every project, including the recovery tool's closure.
  It is small, managed and first-party, and it is still a dependency that was
  not there before, judged at ADR-0019's format-critical bar rather than waved
  through.
- `[LoggerMessage]` partials are more ceremony per message than a call. The
  analyzers leave no choice, and the ceremony buys the event id, but a
  one-line diagnostic is now three.
- Two renderings of the same record — plaintext and redacted — is a second
  thing that can be got wrong. It is covered by a test that fails the build,
  which is the only reason it is acceptable.
- A rolling file sink is durable state the service now writes and must retain,
  rotate and bound. Disk that used to be the user's is now, in a small way,
  ours.

**Neutral**

- Config gains a schema version (3 → 4). The migration machinery for that
  already exists and was exercised at 2 → 3. The 3 → 4 arm moves nothing: a
  schema-3 file simply has no `logging` key, and the property stays null, which
  is exactly "leave every logging decision to the host". The version still has
  to rise, because `UnmappedMemberHandling.Disallow` makes a schema-4 file
  handed to an older build a real compatibility event.
- The two ad-hoc `Action<string…>` delegates disappear. Their call sites become
  typed and levelled; none of the behaviour they drove changes.

## Alternatives considered

**Serilog, or another third-party stack.** Richer sinks, enrichment and
structured output for free, and a large ecosystem. Rejected: it is a
third-party logging stack in a deliberately dependency-light tree governed by a
committed feed ([ADR-0021](0021-consume-bodu-via-committed-package-feed.md)),
and it would contradict ADR-0027 §3's "no exporter packages" for the sake of
convenience in four host processes. The sinks we need are a ring buffer and a
rotating file — and see the amendment below on where the ring came from.

**Keep the `Action<string, Exception?>` delegates and grow them.** Zero new
dependencies. Rejected: it has no level, no category, no event id and no
structure, so it cannot be filtered, correlated or redacted by type — every
property this decision exists to obtain would have had to be hand-built on top
of a delegate, arriving at `ILogger` by a worse road.

**A required `ILogger` constructor parameter.** Impossible to forget, and
honest about the dependency. Rejected on blast radius: several hundred call
sites and most of the test suite, in the same commits as the logging itself.
The optional parameter reaches the same place and can be tightened later if it
ever proves too easy to skip.

**Redact paths everywhere, including the local file.** The strictest reading of
NFR-PRIV-003 and the simplest to reason about — one rendering, no boundary.
Rejected as the wrong trade for the local file specifically: it sits inside the
trust boundary on the machine that holds the files, and a support log that
cannot name the file that failed answers almost none of the questions it exists
to answer. The boundary moved to the transport instead, where the exposure
actually is. [10 §4](../architecture/10-observability.md#4-diagnostics) is
amended to say so rather than left to imply otherwise.

**A `logs` file the client reads by path.** Simplest possible implementation:
hand the client a path and let it tail. Rejected against
[ADR-0028](0028-service-boundary-and-deployment-topologies.md) §5 and T-16 —
the service exposes no raw filesystem access to clients, and a path handed
across the boundary is exactly that, plus a plaintext-path leak by
construction.

**Adopt the Generic Host to get logging configuration for free.** Rejected
again, for the reasons [ADR-0033](0033-hosting-under-an-os-service-manager.md)
first rejected it. That decision named logging as one of the things this
service "either does not need or already has by another means"; what is added
here is the abstraction and two small providers, not a hosting model.


## Amendment (2026-08): the ring buffer is Bodu's, not ours

The decision above reasoned about sinks as things "ours to test" and, on that
basis, a bounded ring was written by hand in `FallbackPlan.Diagnostics`. That
was a mistake of research, not of judgement: **`Bodu.Collections.Generic.Concurrent.ConcurrentCircularBuffer<T>`
already existed**, and it is precisely this data structure — fixed capacity,
`allowOverwrite` for drop-oldest, a lock-free Vyukov MPMC protocol, a
snapshot-based enumerator, MIT.

What made it easy to miss is worth recording, because the same trap is still
there. `Bodu.Core` contains a `Bodu.Collections.*` namespace holding
**extension methods only**. A search of the packages this repository consumes
therefore returns a collections namespace with no collections in it, which
reads like evidence that no such type exists. It is not: the packages come
from `bslater/bodu`'s feed
under a lock-step version, and this repository vendors only the subset it has
needed so far. **The vendored feed is a record of what we have taken, never a
statement of what exists.**

`Bodu.Collections.Concurrent 0.2.0` is now vendored (with its declared
dependency `Bodu.Collections 0.2.0`, which nothing here uses directly) and
`LogRing` keeps only what the buffer does not model: the monotonic sequence and
the non-destructive cursor read that let a reader learn it fell behind.

**Tier.** This is admitted at §2's **operational** bar, not the format-critical
one: `FallbackPlan.Diagnostics` is referenced by the Agent and the CLI alone,
never by `Repository.Format`, so it never enters the standalone recovery tool's
closure. That reasoning holds only while the containment does, so it is a pair
of tests rather than a paragraph — a sweep over every `src` project and a
positive canary, in the shape ADR-0019's other package containments already use.

**Two properties the swap surfaced**, both invisible in the hand-rolled version
and both now covered by tests:

- **Capacity is rounded up to a power of two.** The ring's slot mapping is a
  clean permutation across the position counter's 2^32 wrap *only* at a
  power-of-two capacity; otherwise one slot can misalign once per 2^32
  operations. An always-on service reaches 2^32 log writes, and that fault
  would arrive years late and unreproducible.
- **A snapshot must be filtered and sorted.** `ToArray` is documented as
  best-effort: under sustained churn, after its retry budgets are exhausted, a
  slot that cannot be stabilised contributes `default(T)` — `null` here — in
  preference to returning a torn or stale-generation reference. That is the
  buffer behaving as designed and as `where T : class?` advertises; assuming
  non-null elements was **our** misuse of it, and the fix is to treat an
  unstabilised slot as a record that is simply not in this page. Separately,
  because `Add` stamps the sequence and enqueues in two steps, FIFO order is
  not sequence order. Left alone, the first is a `NullReferenceException` in
  the diagnostics read path under load, and the second silently drops a record
  from the feed. A concurrency test — four threads logging while a reader pages
  — found the first on its first run.

The rotating file sink remains ours: file rotation, retention and owner-only
permissions are policy about this product's state directory, not a general data
structure.

## Amendment (2026-08): the Information tier records change, not routine

A day of real service log made the rule concrete. The scheduler re-reads the
configuration every pass through the logged path — deliberately, so "what was
in force when this ran" is answerable — and the load message (3400) sat at
Information. The result: 347 of the log's 353 Information records were one
sentence repeating that nothing had happened, and the six records that meant
something drowned in it.

The correction keeps both halves. The load record survives at **Debug**, one
per read, so the pass stays reconstructable at the level of routine mechanics.
The **Information** record is now the one only a rememberer can write:
`ServiceRuntime` fingerprints the canonical export of what it loaded and
announces (3742) on the first read and on change — an edit taking effect, in
one line, in the tier an operator actually reads. Reformatting the file is not
an event; changing what it says is.

The general rule this instance pins: a message emitted on a timer belongs at
Debug however interesting its subject, because at Information a timer does not
report events, it manufactures them.

## Amendment (2026-10): the redacted rendering withholds what no type declares

§4 promised that a value is redacted when its declared type says so, and that a
new path-bearing field is protected the moment it is declared. The renderer
kept the first half and not the second. It rendered every value whose type did
not implement `IRedactedValue` as written, and appended an exception's message
in every mode. Three kinds of value were crossing to a paired console in full
because of it: the platform's own "Access to the path '…' is denied." as an
exception's message and as the filesystem's `{Reason}`; peer fingerprints and
set, repository and writer identities logged as strings; and the service's
state and archives directories at startup. `LogPrivacyTests` saw none of it,
because its fake source throws "denied".

[ADR-0081](0081-diagnostic-bundle.md) makes the redacted rendering default-deny.
Across the boundary a value renders only when its declared type says how: an
`IRedactedValue` through its redacted form, a `LogLabel` as written, numbers,
enums and times as written, and anything else, a `string` and an exception's
message included, as `(withheld)`. The exception's type still crosses. A third
mode, `RedactedWithPaths`, is for a diagnostic bundle whose person opted in to
paths: paths and unclassified text render as written, and identifiers still
shorten. Every product hole was classified to match, `LogId` learned to wrap an
identifier already held as text, `ObjectKey` became redactable, and a paired
caller's `read_log` now withholds the exception's message it used to pass on.

Nothing about the service's own log file changes: it renders in full, inside
the trust boundary, exactly as §4 decided.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-08 | Accepted | The shape decided: abstractions in the libraries, sinks in the hosts, redaction by declared type, event-id ranges |
| 2026-08 | Amended | The Information tier records change, not routine: the per-pass configuration load demoted to Debug (3400), change announced from the runtime that can see it (3742) |
| 2026-08 | Accepted | Built: abstractions in twenty-four projects, per-project `Log.cs`, and the ring, rolling file and renderer in `FallbackPlan.Diagnostics` |
| 2026-08 | Accepted | Built: every host composes a real factory, the two untyped delegates deleted, `--log-level` and `FALLBACKPLAN_LOG_LEVEL`, and the `logging` object in `config.json` schema 4 |
| 2026-08 | Accepted | Built: contract 1.15's `get_diagnostics`, `read_log` and `set_log_level`; the `fallbackplan logs` verb and the console's Diagnostics view; the publish-and-restore call sites and `LogPrivacyTests` over them. Call-site coverage is complete: the 61-declaration register is empty, twelve by deletion and the rest wired, with drills asserting records arrive rather than only that call sites exist |
| 2026-08 | Accepted | Corrected: a log directory that cannot be created no longer stops the process. The rolling sink was opened eagerly while composing logging, which is the first thing every agent verb does — so a state directory the current user cannot write took down `install`, the one verb whose job is to set up the account that could write it. The sink now degrades to the ring and reports why on standard error, and `get_diagnostics` reads `DurableSink` off the sink rather than off the requested directory. `install` composes no file sink at all: it prints a unit and touches nothing, and a `logs` directory created by whoever registers the service is one the service account is about to be unable to write |
| 2026-10 | Amended | [ADR-0081](0081-diagnostic-bundle.md): the redacted rendering is fail-closed — a value crosses only when its declared type clears it, an exception's message is withheld from a paired caller, `LogLabel` vouches for words safe everywhere, identifiers held as text are `LogId`s, `ObjectKey` is redactable, every product hole is classified, and a third rendering serves a diagnostic bundle opted in to paths |
| 2026-10 | Amended | [ADR-0082](0082-the-recovery-tools-diagnostic-bundle.md): §4's rule, as ADR-0081 left it, now lives in Domain beside the types it reads, and the standalone recovery tool's diagnostic bundle renders through it; the tool's own log still keeps to the console, and it writes a bundle only when asked |

The diagnostics verbs moved from the contract 1.13 this document originally
named to **1.15**: 1.13 was taken by first-run setup
([ADR-0044](0044-first-run-setup.md)) and 1.14 by the installation recovery kit
([ADR-0013](0013-recovery-kit.md)).

**One thing this ADR did not anticipate**, recorded because it nearly cost the
privacy guarantee its proof: declaring a `[LoggerMessage]` and calling it are
separate acts, and phase 2 did far more of the first than the second. Sixty-one
declarations had no call site, and the eleven path-carrying ones on the
publish-and-restore path had none — so the headline privacy test would have run
over an empty capture and passed. `LoggingShapeTests` now refuses a declaration
without a call site, against a register that may shrink and never grow.

### Amendment: three assemblies stay silent

Emptying that register settled a question this ADR had answered too quickly.
The level-discipline section above says "pure codecs in `Repository.Format` log
at `Trace` only, so the recovery tool stays quiet". Wiring that turned out to
cost more than it is worth, and the honest resolution is that those assemblies
log **nothing at all**:

- **`Repository.Format`** (36 files) and **`Repository.Crypto`** (21) expose
  their work through *static* parse, encode and derive methods. Logging from
  them means an `ILogger` parameter on the public API that the standalone
  recovery tool and the committed conformance fixtures both call — in exactly
  the two assemblies NFR-PORT-001 keeps smallest, for the machine that was
  rebuilt this morning. A parameter added to every codec entry point to carry
  three `Trace` messages is a poor trade, and the recovery tool "staying quiet"
  is better served by having nothing to say.
- **`Repository.Segmentation`**'s one message answered "why did a barely
  changed file re-archive almost entirely" — which the publisher's per-file
  record already answers, carrying the segment count and how many were written.

What was lost with `Repository.Crypto`'s file was a good rule, so it is
recorded here instead: **no message in this product takes a key, a passphrase,
a salt or a derived scalar as a parameter** — not redacted, not hashed, not
truncated. Specification 03 §8 forbids key material in any log, and the safest
way to honour a rule like that is to leave no parameter it could be passed
through.

Two security-relevant events from that file are not lost either: a failed
unwrap and a refused sealed envelope already surface as typed exceptions, which
the hosts log by name at the boundary where the operation was asked for.
### Amendment: reshaped, not just wired or deleted

Emptying the register surfaced a third category the plan had not anticipated.
Twelve declarations were deleted and the rest wired, but seven could not be
wired as written, because the message described work the code does not do:

| Declaration | What it promised | What is there |
|---|---|---|
| `Packing.SpoolCheckpointed` | a record count, as though the sidecar were refreshed as records landed | it is written once, at create; every field is fixed for the blob's life (05 §6.2), so the hole was always zero |
| `Packing.BlobSealed` | one seal record | two callers seal — `ArchiveSession` for data, `ManifestBuilder` for metadata — so it now names the class, which is what let its drill fail when the data plane's logger was removed |
| `Catalogue.CatalogueOpened` | a generation | the catalogue opens before anything reads a descriptor; it reports instead whether the cache on disk was reused, created, or discarded |
| `Catalogue.RebuildStarting` | a repository id and a reason | a rebuilder holds a loader, not a repository, and the reason belongs to whoever decided to rebuild |
| `Replication.ReplicationStarting` | objects and bytes to copy | the copier streams from a listing and never totals the work; it knows the destination's opening inventory, which is what decides the cost |
| `Replication.CopyFailed` | a per-object copy failure | a failed put throws and stops the pass by design; the silent failure is a *delete* the destination declined during convergence, which 3002 now reports |
| `Retention.CollectionComplete` | bytes reclaimed, as one number | the sweep counts objects and only the trim knows bytes; both halves report as each measures itself |
| `Restore.Quarantined` | a per-item quarantine | the quarantine directory is where every item lands by default; the notable event is a destination that was already occupied, which has two outcomes — the restored copy moved, or the live file did — and now has two messages |

A declaration that promises a count nothing computes is the same hazard the
register exists to expose, and harder to see: it survives a "is it called?"
check the moment somebody wires it with a plausible-looking zero.

### Amendment: the sinks stay in the hosts, and now so does the proof

This record's §1 division — libraries take the abstraction, the hosts own the
factory and the sinks — was held by `ArchitectureTests/LoggingShapeTests`,
which proves that only `FallbackPlan.Diagnostics` references the concrete
logging package. That covers a sink arriving as a *package*. It never covered a
sink that writes somewhere rather than to a file: `Diagnostics` holds the
rolling file and the ring, and nothing stopped one of them growing a client and
posting records at a URL, because `System.Net.Http` needs no package reference
at all.

`ArchitectureTests/TelemetrySilenceTests` closes that (2026-09): no `src`
assembly references an HTTP client, and outbound capability is confined to the
five that are the peer protocol and the loopback IPC — `Diagnostics` is not
among them.

> **Amended 2026-10 ([ADR-0091](0091-an-s3-compatible-destination.md)).**
> One `src` assembly now references an HTTP client, by name: `Storage.S3`,
> the S3-compatible provider. `Diagnostics` is still not among those that
> may, so a sink still cannot post anywhere.

> **Amended 2026-10 ([ADR-0093](0093-an-azure-blob-destination.md)).**
> Two do: `Storage.AzureBlob`, the Azure Blob provider, is the second.
> `Diagnostics` is still not among them.
 The same commit found and closed a gap in the guard beside it:
`DependencyRuleTests.AllSourceAssemblies`, which the cryptography and
recurrence containment rules iterate, named twenty-one of the twenty-four
projects under `src/` and omitted `Diagnostics`, `Replication` and `Retention`
— the three with no `AssemblyMarker` to reach them by. The logging sinks were
the assembly a telemetry rule most needed to cover and the one the list could
not see. The reasoning is [ADR-0027](0027-services-scheduling-status-telemetry.md)
§3's, amended there; this record carries the consequence for its own §1.

### Amendment: a call site is not a logger

The register proved every declaration is *called*. Nothing in the type system
proves a real logger reaches the call — a host that forgets `LoggerFor<T>()`
still builds, still backs up, and still writes a log file missing the layer you
wanted, which is exactly how the first privacy drill produced a one-line file.
Three suites close that gap by asserting records arrive, by event id, through
real work: `Repository.Tests/EnginePlaneLoggingTests` over a publish and
restore, `Replication.Tests/CopierLoggingTests` over a copy and a convergence,
and a retention drill over an applied pass.


| Date | Status | Note |
|------|--------|------|
| 2026-08 | Amended | The ring buffer is `Bodu.Collections.Concurrent`'s, not hand-rolled; operational tier, pinned by canary |
| 2026-09 | Amended | Range 3300–3399 retired with the platform keystore (format 1 withdrawn, [ADR-0014 Amendment 1](0014-format-versioning-and-stability.md#amendment-1-2026-09--format-1-withdrawn-before-freeze)); `Protocol` keeps 3200–3299 |
| 2026-09 | Amended (event 3100) | The recovery tool's event 3100 records the archive descriptor read — repository id and format — rather than the recovery kit read, because there is no kit ([ADR-0060](0060-the-passphrase-is-the-recovery-credential.md)); 3101 and 3102 are unchanged, and the 1.14 numbering note above stays as history |
| 2026-09 | Amended | §1's division extended to the network: no sink may reach for an HTTP client, which needs no package reference and so escaped `ArchitectureTests/LoggingShapeTests` (`ArchitectureTests/TelemetrySilenceTests`; reasoning at [ADR-0027](0027-services-scheduling-status-telemetry.md) §3's 2026-09 amendment) |
| 2026-09 | Accepted | Built: a trace tier at the two seams a conversation crosses, restored after the merge at 9fb5ab6 lost it — the merge dropped the service's, whose ids collided, and 38c4df3 removed the console's once its call sites were gone. Every verb crossing the service's command seam leaves one line naming the command, the result and the time (3784), and the provisioning verb says how it classified the ceremony (3785); the merged line's ids for these, 3758 and 3760, were already this branch's. The console keeps the merged line's ids: the request line (4110), the setup outcome (4111), the command relay (4113) and the static asset (4114). 4112 was the recovery-kit rebuild's outcome and stays unused ([ADR-0060](0060-the-passphrase-is-the-recovery-credential.md)). Both tiers are asserted arriving through real dispatch, as the amendment above requires: `Hosts.Tests/CommandTraceLoggingTests`, `Web.Tests/SetupCeremonyLoggingTests` |
| 2026-10 | Amended | One `src` assembly may reference an HTTP client, `Storage.S3`, by an allowlist of one ([ADR-0091](0091-an-s3-compatible-destination.md)); `Diagnostics` still may not |
| 2026-10 | Amended | A second `src` assembly may reference an HTTP client, `Storage.AzureBlob` ([ADR-0093](0093-an-azure-blob-destination.md)), and logs in 2750–2799, the half of the 2700–2799 block `Storage.S3` never used; `Diagnostics` still may not |
| 2026-12 | Amended | [ADR-0072 Amendment 5](0072-snapshot-based-capture.md#amendment-5-2026-12--the-helpers-service-definitions-and-its-log): the snapshot helper logs, in 4200–4299, through a sink of its own in its host, `SnapshotHelper/HelperLog`, since it may not reference `FallbackPlan.Diagnostics`; each service manager keeps its output (`ArchitectureTests/LoggingShapeTests`, `SnapshotHelper.Tests/SnapshotHelperLogTests`) |
