# ADR-0032 — MSTest is the test framework, and property tests keep FsCheck

**Status:** Accepted · **Date:** 2026-08 · **Supersedes:** the xUnit choice, which was never recorded

---

## Context

The suite was written on xUnit — not by decision, but because it was the default in the project template. 966 tests across thirteen projects accumulated on it.

Moving to MSTest is a house-standard call rather than a technical one, and the technical question that mattered was whether anything would be *lost* in the move. Two things nearly were.

## Decision

**MSTest 3.11 throughout.** `[Fact]` and `[Theory]` become `[TestMethod]`; `[InlineData]` becomes `[DataRow]`; `[MemberData]` becomes `[DynamicData]`; constructor-and-`IDisposable` lifecycle carries over unchanged, because MSTest builds an instance per test the same way.

**Platform gating collapses from two attributes into one.** Under xUnit, skipping lived on the attribute that declared the test, so restricting a fact and restricting a theory needed `PlatformFactAttribute` and `PlatformTheoryAttribute` separately. MSTest evaluates a `ConditionBaseAttribute` independently of how the test is fed, so both become one `PlatformConditionAttribute` that composes with anything. The trait discoverer that published the platform for filtering is gone too — MSTest reads test categories directly, so `PlatformTraitAttribute` is now a thin alias over the built-in category.

**Property tests keep FsCheck and lose only the attribute.** FsCheck ships runner integrations for xUnit and NUnit and none for MSTest, so `[Property]` has no equivalent. It does have what that attribute is built on: `Check.Method` takes a `MethodInfo`, generates arguments for its parameters, shrinks any counter-example, and throws on failure. `PropertyCheck.Holds` drives exactly that from an ordinary `[TestMethod]`, so all 22 properties still generate, still shrink, and still report their seed. The behaviour is unchanged; only the declaration moved.

**Sequence equality becomes explicit.** This is the one place the two frameworks genuinely disagree. xUnit's `Assert.Equal` special-cased sequences and compared them element by element; MSTest's `Assert.AreEqual` compares two arrays by reference, so two distinct arrays of identical bytes are unequal to it. A great deal of this suite means the former — a restored file matches the original, an encoding round-trips, a listing is in specification order — so those 100-odd sites now say `SequenceAssert.AreEqual`.

`SequenceAssert` is deliberately a **separate name**, not an overload of `AreEqual`. An overload taking `IEnumerable<T>` loses to the exact-match generic one whenever the argument is an array, so it would bind at some call sites and not others — the same assertion meaning two different things depending on the static type in front of it. A distinct name cannot be got silently wrong.

## Consequences

**Positive**

- `DataRow` is type-checked against the parameter where `InlineData` was not, which caught several rows passing `int` where the method took `byte` or `uint`. Those were latent conversions nobody had noticed.
- The framework is the house standard, so a contributor is not learning a second one to read the tests.

**Negative**

- A sequence comparison is now two characters longer to write and one more thing to remember. The alternative — an implicit overload — was rejected above for being worse.
- FsCheck properties are two members rather than one: a `[TestMethod]` naming the behaviour and a `…Property` method holding it. The pairing is by name, checked at run time rather than by the compiler.

**What the migration nearly lost, and how it was caught**

Two conversion defects would have left tests *silently absent* rather than failing:

1. `[TestClass]` went on the abstract `ObjectStoreContractTests` — which MSTest skips — and not on the concrete subclass that inherits its tests. **Fourteen contract tests stopped running.** Under xUnit no marker was needed, so there was nothing to get wrong.
2. Three property-test classes never received `[TestClass]` at all, because the pass that added it ran before the pass that turned `[Property]` into `[TestMethod]`. **Ten more stopped running.**

Neither showed up as a failure. Both were found by comparing the per-project test counts against the pre-migration run and refusing to accept a total that had dropped — 942 against 966. The count is the only thing that detects a test that has stopped existing, and it is now the check to repeat after any framework-level change.

A third defect *did* fail loudly, and is worth recording because it inverted an assertion: a rewrite turned `Assert.ThrowsAny<T>` into `Assert.Throws<T>` and then, in the same pass, `Assert.Throws<T>` into `Assert.ThrowsExactly<T>` — so three tests that accepted a derived exception came to demand an exact one. Order-dependent rewrites over the same text are how that happens.

## Alternatives considered

**Keep the five FsCheck projects on xUnit and run a mixed solution.** Rejected: the reason to standardise is that a reader meets one framework, and "except in these five projects" undoes it. The conversion turned out to cost one helper class.

**Write an xUnit-compatible `Assert` shim over MSTest.** It would have made the migration a package swap. Rejected as the worst of both — the tests would read as xUnit, be MSTest underneath, and the shim would be a third dialect to maintain and to get subtly wrong.

**Convert assertions mechanically and accept the risk.** Rejected for sequence equality specifically. Reference comparison of two equal arrays *fails* rather than passing, so the risk was noise rather than false confidence — but 100 red tests hide the handful that are red for a real reason.

## Amendment (2026-09): the two largest suites run their classes concurrently

Every project ran its tests one at a time: MSTest does unless an assembly asks otherwise, and none did. CI's test step lasts as long as its slowest assembly, which is Hosts.Tests on every platform. Run that way on Linux, its 605 test durations summed to 480 seconds of a 481-second run. Three of its classes, measured alone, used between 0.4 and 1.3 of four cores. The least busy was a peer suite, which spends most of its time waiting.

Hosts.Tests and Repository.Tests now run their classes concurrently, one worker per core, while the tests inside a class still run in order (`Parallelism.cs` in each). That is safe because every test owns its directories, stores, sockets and passphrase variable, so all a class can share with another is the process. What runs alone says which part of the process it shares, in a comment beside its `[DoNotParallelize]`:

- **A process-wide listener**: `NetworkSilence` hears every socket in the process, and a `MeterListener` every meter.
- **Process-wide settings**: the installation-wide environment variables that every host resolving a default location reads, and `CultureScope`, which sets the default culture for every thread.
- **The two test hooks the product keeps as process-wide properties**, `ServiceRuntime.ArchiveFormatVersion` and `FanOut.ReadBackBudget`. Only the nine methods that set them are marked, not their classes, so the rest of those classes still runs concurrently. Each hook's own documentation now says so.
- **Four drills whose assertions are about real durations**: the background window's parking, a real capture's preemption, and the max-pause bound and escalation delay at the scheduler.

> **Amended (2026-09):** the two test hooks now belong to the flow that sets them, and the nine methods run concurrently. See [Amendment 3](#amendment-3-2026-09-the-two-test-hooks-belong-to-the-flow-that-sets-them).

Fifty-four host classes had carried `[DoNotParallelize]` with no reason recorded. While nothing ran in parallel it did nothing, and it had been copied from class to class; forty-eight lost it. One failure in the first parallel run found a hook the audit had missed. That failure is why the hooks are named above rather than assumed away.

The audit also found a defect in the product, not a test. The scanner's owner and group name cache was unlocked, so the writer pool's concurrent scans could corrupt it or record the wrong name. It is fixed under FR-MAN-003, drilled by `Filesystem.Tests/PosixNameCacheTests`.

Measured on Linux with four cores, each suite alone on the machine, as the duration the test run reports. Before is the same build with parallelisation switched off at run time, once for Hosts.Tests and three times for Repository.Tests. After is three runs each.

| Suite | Before | After | Tests |
|---|---|---|---|
| Hosts.Tests | 8m00s | 2m49s to 2m53s | 605 before and after |
| Repository.Tests | 53s to 59s | 25s to 26s | 738 before and after (731 passed, 7 skipped) |

A whole-solution run is not a baseline for one assembly, because the other assemblies share the machine during it. In one, Hosts.Tests reported 9m01s, against 8m00s alone.

What runs alone is paid for in full. In one parallel Hosts.Tests run, the 556 tests that run concurrently took 117 seconds, and the 49 that run alone took 57 more. MSTest starts them only once the concurrent batch has finished, and they never overlap one another.

To rule concurrency in or out of a failure, run the suite serially without editing it: `dotnet test` with `-- RunConfiguration.DisableParallelization=true` after its other arguments.

This record's own rule after a framework-level change is to compare the counts, and they match.

## Amendment 2 (2026-09): every suite runs its classes concurrently

After the amendment above, CI's test step was bounded by Hosts.Tests on every platform, at 6m27s to 6m53s, and the longest suite still running serially came next: Retention.Tests, at 3m00s to 4m12s.

Every test project now carries the same `Parallelism.cs`, except two: PerformanceTests, whose benchmarks measure real durations, and Web.DomTests, which drives one browser. The audit found the suites already built for it. Every test writes under a name of its own, and the only process-wide state the product lets a test change is the two hooks named above. What runs alone says why, beside its `[DoNotParallelize]`:

- **CultureScope's users**: `HostileCultureTests`, and one method each in `PassphraseStrengthTests` and `PathRuleHostileNameTests`.
- **The installation-wide state variable**: the one method in `WebConsoleOptionsTests` that sets it.
- **A real duration**: `RollingFileSinkTests`' bound on how long 10,000 queued lines keep the caller.
- **`LocalEndpointTests`** already ran alone, with its reason: the per-user fallback directory is machine-global.

> **Amended (2026-12):** Web.DomTests runs its classes concurrently too: the one browser serves each test a context of its own. See [Amendment 5](#amendment-5-2026-12-the-browser-suite-runs-its-classes-concurrently).

`PeerRetentionTests` lost a marker that recorded no reason, as forty-eight host classes did above. The CLI suite's harnesses share one passphrase variable across the process. They can, because each writes the same value and none clears it, and the harness now says so beside the name.

Measured on Linux with four cores, each suite alone on the machine: the same build serially, then three runs in parallel.

| Suite | Before | After | Tests |
|---|---|---|---|
| Retention.Tests | 1m28s | 41s to 42s | 102 before and after (101 passed, 1 skipped) |
| Cli.Tests | 28s | 15s to 16s | 77 before and after |
| InterruptionTests | 15s | 7s to 9s | 111 before and after |
| Web.Tests | 10s | 4s | 148 before and after |
| Protocol.Tests | 10s | 6s | 245 before and after |

The other ten suites take a few seconds either way, and their counts match too. On CI the gain will be smaller, because there every assembly already runs beside the others on four cores.

## Amendment 3 (2026-09): the two test hooks belong to the flow that sets them

Everything that runs alone runs after the concurrent batch, one test at a time, and nine of the tests in Hosts.Tests' alone phase were there only because they set `ServiceRuntime.ArchiveFormatVersion` or `FanOut.ReadBackBudget`. In one run they took 23 of that phase's 57 seconds.

The hooks now keep their value in an `AsyncLocal`. A value set belongs to the flow that set it and to the work that flow starts afterwards; everywhere else a hook reads its default. So a test that sets one before starting its runtime runs beside every other class, and an archive created or a read-back run anywhere else still takes the default. Amendments 1 and 2 describe the hooks as process-wide; that is what this replaces.

Three facts make it safe:

- **Each of the nine sets its hook first**, before any runtime, host or peer starts, so everything that reads the hook is work the test's flow starts afterwards.
- **Nothing in the product stops the context flowing**: no `SuppressFlow`, no unsafe queueing, no unsafe timer registration.
- **The tests would notice if the value did not arrive.** Their subjects depend on it: a digest-tier proof exists only below format 3, and an upgrade record needs an archive created at 2.

`Hosts.Tests/TestHookScopeTests` holds the rule. One flow sets each hook and holds it while another reads it, and the setting flow then reads it again from work it starts only afterwards. Before the change the other flow saw the value: format 2 where it expected 3, and a budget of 5 where it expected 16. The Dispose methods that reset the hooks after every test are gone, because a value set in a test's own flow ends with it.

Measured on Linux with four cores, Hosts.Tests alone, three runs after the change against Amendment 1's three:

| | Before | After |
|---|---|---|
| Duration | 2m49s to 2m53s | 2m33s to 2m37s |
| Alone phase | 57s, 49 tests | 31s to 34s, 40 tests |
| Tests | 605 | 607: the same 605 and the two above |

In each run all nine methods ran inside the concurrent batch, each overlapping tests of other classes.

## Amendment 4 (2026-09): on CI, only the critical path runs concurrently

Amendment 2 measured each suite alone and expected CI to gain less. On two platforms CI gained less than nothing. The baseline is the run for Amendment 1, when only Hosts.Tests and Repository.Tests ran concurrently. Over the next two runs the Windows test step went from 7m35s to 9m42s and 9m53s, and the macOS one from 7m01s to 9m06s and 8m14s. Linux varied too much between runs to say either way: 5m03s, then 7m31s for the same tests.

CI now keeps every test's timing, and the timings show why. Every assembly shares one three- or four-core runner, and the step ends when Hosts.Tests does.

- On Windows, its four workers were busy from the first minute to the eighth.
- Meanwhile the other assemblies, concurrent since Amendment 2, kept up to eleven more tests in flight, and finished at eight minutes.
- Hosts.Tests' concurrent batch took 500 seconds there, against 122 on a quiet machine.

The other assemblies were never the critical path: they finish before Hosts.Tests either way. Running their classes concurrently only moved CPU from the one assembly the step waits for to the ones it does not.

So on CI, where `CI` is set to true as GitHub Actions sets it, every test project but Hosts.Tests runs one class at a time. `tests/Directory.Build.props` names `off-critical-path.runsettings` for them there. Elsewhere nothing changes: every suite runs its classes concurrently, as Amendment 2 measured, and the classes are exactly as audited. A concurrency defect in one of those suites would therefore show on a developer's machine first, not on CI.

> **Amended (2026-12):** Web.DomTests is exempt as well, because its suite runs in a job of its own. See [Amendment 5](#amendment-5-2026-12-the-browser-suite-runs-its-classes-concurrently).

Checked locally, with `CI` set and without it:

- Retention.Tests ran one test at a time with it (no overlapping pairs, 1m27s) and concurrently without it (270 pairs, 41s).
- Hosts.Tests stayed concurrent with it.
- The settings file combines with CI's coverage collector and results logger, giving one report and one results file per run.

The next runs will report what CI makes of it, and the status history will record the result.

### The first run with it (2026-09)

The run for the commit that made the change, against the two runs before it:

| Test step | Before | After |
|---|---|---|
| Windows | 9m42s and 9m53s | 8m49s |
| macOS | 9m06s and 8m14s | 6m00s |
| Linux | 5m03s and 7m31s | 7m40s |

Hosts.Tests' concurrent batch fell from 500 seconds to 431 on Windows and from 382 to 281 on macOS. On Linux it held at 368, against 361. The macOS step is the fastest it has been, and the Linux one is where the last run left it.

The next run, for the documentation-only commit that recorded this, gave 8m40s on Windows, 6m33s on macOS and 3m35s on Linux. Windows and macOS stayed where the first run put them. Linux varied as it has throughout.

The Windows step is faster but not back to Amendment 1's 7m35s, because Cli.Tests is now a second critical path there:

- Its first test started 152 seconds after its run did. On macOS and Linux the wait was 6 and 13 seconds.
- Run one class at a time, it then took 362 seconds; run concurrently, it had taken 266.
- It finished at 511 seconds, beside Hosts.Tests at 516.
- Most of that time is its `CommandTests` class: 285 seconds on Windows, against 47 on Linux and 23 on macOS.

Why Cli.Tests is so much slower on Windows is not yet known, and it is what to look at next.

### What the Windows finding was (2026-09)

Most of it was one wait, paid by every CLI command. A command asks for a local service before it takes direct mode. On Windows a named pipe that does not exist raised no error of its own, so the client waited out its two-second connect timeout before it was told. These tests run commands against state directories with no service, so every command paid it, as every command on a person's machine with no service did. [ADR-0028](0028-service-boundary-and-deployment-topologies.md)'s conformance fix of the same month ended it, under NFR-OPS-009: the client now checks that the pipe exists before it waits for one.

Here are the two CI runs of the commit that fixed it, against the two runs of the commit before it, on Windows:

| | Before | After |
|---|---|---|
| The no-service connect | 2.01 s and 2.00 s | 0.004 s and 0.006 s |
| `CommandTests` | 136 s and 57 s | 15 s and 60 s |
| Cli.Tests, first test to last | 207 s and 167 s | 54 s and 131 s |

The Test step took 4m47s and 8m37s before, and 6m17s and 7m07s after. It waits for Hosts.Tests, whose own run took anywhere from 4m18s to 7m52s over these four, so the step shows nothing either way about this change.

The wait before Cli.Tests' first test is a separate cost, and the fix did not touch it. It was 55 and 9 seconds before, and 5 and 276 after. It is not Cli.Tests' own. In one of the runs before, ArchitectureTests waited 144 seconds instead, and in each run at most one assembly waited longer than 30 seconds. What an assembly waits for before its first test on Windows is not yet known, and it is what to look at next.

## Amendment 5 (2026-12): the browser suite runs its classes concurrently

Amendment 2 left Web.DomTests running one class at a time because it drives one browser. The browser never needed that. Every test opens a browser context of its own, and Chromium serves contexts side by side as it serves tabs. Every test also starts its own console host, with its own state directory, port and fake service (`DomHarness`). So a class shares nothing with another but the browser process, and no test changes state the process holds: the one process-wide setting, the expectation timeout, is set once, before any test starts.

The suite had reached 528 tests and took 24m03s of the thirty minutes ADR-0073 Amendment 2 gives it on CI. It now carries the same `Parallelism.cs` as the others, one worker per core.

On CI it is exempt from Amendment 4's settings. Amendment 4 runs the other assemblies one class at a time so that they leave Hosts.Tests, which the test step waits for, its cores. The browser suite runs in a job of its own (ADR-0073), on a runner it shares with nothing, so there its own classes are the critical path. `tests/Directory.Build.props` names it beside Hosts.Tests.

The first concurrent run found a race in the audit's own reading, not in the console. Eight of the audit's helpers read Chromium's accessibility tree through the browser's protocol, then ask after the nodes it names. The console redraws as its polls are answered. Once the page's memory has been collected, a node removed by a redraw is no longer known by the id the tree gave it, and the protocol answers "No node found for given backend id". With four classes contending for four cores the readings were slow enough to meet one. It happened in the walk of every place, on a folder's listing still drawing its neighbours.

Each helper now reads through `CdpReading`. A reading caught by a redraw is taken again whole, from the drawing that replaced it, for up to ten seconds. `CdpReadingTests` holds it on a page that redraws eighty controls without pause while its memory is collected. Before the change, the two helpers that ask after every control failed there in five runs of five; after it, they passed in five of five. A page that never stops redrawing is still refused, in the protocol's own words, and a reading refused for any other reason is not taken again.

The third of the next three runs found two more races of the same kind. Each was in a reading of a view the console was still drawing, and each had passed one class at a time only because the reading always came first:

- **The text-enlarging rule** measures every word before the text is enlarged and again after, by a mark set on each element. Each measuring numbered its marks from nought. The notices view drew its rows between the two measurings, the rows took marks already given, and eleven words were compared with rows drawn later. The page now counts the marks it has given, held by `Web.DomTests/TextResizeTests` (ADR-0036 Amendment 41).
- **The walk of every place** read the diagnostics view before the service had said where its log's records go. Once, it read the view after, and saw a "Ring" row whose use of a sensory word no entry listed. The step that shows a view, which every rule shares, now waits for that card, and the row is listed (ADR-0036 Amendment 50).

Measured on Linux with four cores, the suite alone on the machine: the serial runs are those of ADR-0036 Amendment 50, and the concurrent ones are the two in each font with every fix in place.

| Font | Before | After | Tests |
|---|---|---|---|
| Inter | 25m17s | 7m54s and 8m17s | 528 before; 533 after, the same 528, the four `CdpReadingTests` and the one `TextResizeTests` |
| DejaVu Sans, as CI draws it | 25m40s | 7m56s and 8m08s | the same |

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-08 | Accepted | 966 tests across thirteen projects; count verified identical before and after |
| 2026-09 | Amended | Hosts.Tests and Repository.Tests run their classes concurrently; what runs alone says why beside `[DoNotParallelize]`; on Linux, each suite alone, 8m00s to under 3m and under 1m to under 30s, counts identical before and after |
| 2026-09 | Amended | Every test project but PerformanceTests and Web.DomTests runs its classes concurrently; on Linux, Retention.Tests 1m28s to 42s or less and Cli.Tests 28s to 16s or less, counts identical before and after |
| 2026-09 | Amended | The two test hooks belong to the flow that sets them, held by `Hosts.Tests/TestHookScopeTests`; the nine methods that set them leave the alone phase, which falls from 57s to 34s or less, and Hosts.Tests from 2m49s to 2m37s or less |
| 2026-09 | Amended | On CI only Hosts.Tests runs its classes concurrently: the other assemblies' concurrency took cores from the critical path, and the Windows test step went from 7m35s to 9m42s and 9m53s |
| 2026-09 | Amended (Amendment 4 measured) | First CI run with the cap: the test step took 8m49s on Windows (from 9m42s and 9m53s), 6m00s on macOS (from 9m06s and 8m14s) and 7m40s on Linux (from 5m03s and 7m31s); on Windows Cli.Tests is now a second critical path, for a reason not yet known |
| 2026-09 | Amended (Windows finding) | Cli.Tests' Windows slowness was mostly a two-second wait that every CLI command paid for a service pipe that did not exist, ended by ADR-0028's conformance fix under NFR-OPS-009: the no-service connect fell from 2 s to under 10 ms, and CommandTests from 136 s and 57 s to 15 s and 60 s. The wait some assembly makes before its first test on Windows is separate and not yet explained |
| 2026-12 | Amended | Web.DomTests runs its classes concurrently, on CI too, where its suite has a job of its own; the audit's protocol readings are taken again when a redraw removes a node they name, held by `Web.DomTests/CdpReadingTests`; the text-enlarging rule's marks and the walk's reading of the diagnostics view no longer race a redraw; on Linux the suite fell from 25m17s to under eight and a half minutes in both fonts |
