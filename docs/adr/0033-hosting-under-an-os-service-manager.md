# ADR-0033 — Hosting the agent under an OS service manager

**Status:** Accepted · **Date:** 2026-08 · **Builds on:** [ADR-0028](0028-service-boundary-and-deployment-topologies.md)

---

## Context

[ADR-0028](0028-service-boundary-and-deployment-topologies.md) decided the service *boundary* — one writer per repository, a local binding always present, the passphrase drawn from the platform keystore so a machine backs itself up unattended — and deliberately stopped there. It said nothing about how the process is *launched and supervised* by the operating system. Until now the agent ran only as a foreground console process: `fallbackplan-agent run …` looped until Ctrl+C, and the only signal it handled was `Console.CancelKeyPress`.

That is enough to run it by hand and no more. It cannot be registered in the Windows service registry (the Service Control Manager), started by systemd at boot, or supervised by launchd. Worse, under systemd and launchd a *stop* is delivered as `SIGTERM`, which the agent did not handle — so the default action, terminating the process outright, would take effect: the kernel would release the writer lock, but no in-flight backup would finish and none of the disposal that flushes state would run. "The service backs its machine up unattended" (FR-SVC-008) is only true once the OS can own the process's lifetime.

Two things ADR-0028 already settled make this a small piece of work rather than a large one. Unattended unlock is solved: the passphrase comes from the per-account keystore, seeded once by `unlock`. And graceful shutdown already works end to end — a single `CancellationToken` threads from the entry point through the run loop and the listeners, and cancelling it unwinds the `finally`/`await using` chain that releases the writer lock and returns exit 0. What was missing was only the wiring from each manager's *stop* onto that token, and a way to produce the registration itself.

## Decision

**Translate every manager's stop onto the existing cancellation, and add nothing else to the run loop.**

> **Amended 2026-08 ([ADR-0049](0049-service-lifecycle-hygiene.md)):** the
> run loop gained exactly one thing since: an outer recycle iteration for
> the Owner's `restart_service`, which tears the runtime down and starts it
> again **in the same process** — chosen precisely because the units this
> record generates give a process exit three different restart behaviours
> on three platforms, and this record forbids the agent realigning them.

 `ServiceProcessHost` is the one entry the process calls. On a console or under systemd/launchd it registers `Console.CancelKeyPress` (SIGINT, as before) *and* `PosixSignalRegistration` for `SIGTERM` — the signal systemd and launchd send — both routed to the same `CancellationTokenSource.Cancel()`. There is no new shutdown path: the manager's stop and an operator's Ctrl+C converge on the code that already unwinds cleanly.

**On Windows, bridge the Service Control Manager with `ServiceBase`, not the Generic Host.** `WindowsServiceHost` is a `System.ServiceProcess.ServiceBase` subclass: the SCM starts the process, `OnStart` launches the agent on the cancellation token, and the SCM's stop cancels it and waits for the writer lock to release before the process exits. The process detects that the SCM (rather than a console) started it and hands off; otherwise it takes the signal path above. We did **not** adopt `Microsoft.Extensions.Hosting` and its `UseWindowsService()`/`UseSystemd()`. The agent is a hand-rolled console app by consistent choice across this solution, and pulling in the Generic Host to attach one lifetime would be a large architectural change to gain machinery — readiness, restart, logging — that this service either does not need or already has by another means.

**Generate the registration; never perform it.** The `install` verb prints the artifact that would register the agent — a systemd unit, a launchd LaunchDaemon plist, or the Windows `sc.exe` commands — to standard output, so it can be redirected to a file, with the apply steps and the unlock reminder on standard error. It opens no repository and no keystore and changes nothing on the machine. The alternative, shelling out to `systemctl`/`launchctl`/`sc.exe` to register the service directly, was rejected: it would run privileged, mutate the system in ways an operator cannot inspect first, and — because it is an OS mutation — could not be tested on CI at all. A printed definition is inspectable before it is applied, and its generation is pure text that is verified on every platform.

> **2026-12 ([ADR-0072 Amendment 5](0072-snapshot-based-capture.md#amendment-5-2026-12--the-helpers-service-definitions-and-its-log)).** `install --snapshot-helper` prints a second service's definition the same way: the snapshot helper's, which runs as root or LocalSystem and admits the account this record's definition runs the agent as, named by the same `--user`, `--name` and `--target`. It is printed and never applied, and its lifecycle is tested live under all three managers as the agent's is.

**Provisioning stays an explicit, out-of-band step.** The generated artifact names the account the service runs as, and the printed guidance states the rule ADR-0028 §9 already implies: run `unlock` once *as that same account* before the service starts, or the boot-started process exits 1 with no passphrase. The keystore is scoped to the account, so the operator seeding it and the service reading it must be the same identity.

> **Amended 2026-09.** The step is `setup`, not `unlock` ([ADR-0028 §9](0028-service-boundary-and-deployment-topologies.md) retired; format 1 withdrawn, [ADR-0014 Amendment 1](0014-format-versioning-and-stability.md#amendment-1-2026-09--format-1-withdrawn-before-freeze)). The rule is the same shape: run first-run setup once *as the account the service runs as*, so the write credential it stores is readable at boot with nobody present. `install`'s printed guidance says so.

The generated unit uses `Type=simple` (systemd) / a plain LaunchDaemon (launchd) / `start= auto` (Windows). There is no `sd_notify` readiness protocol and no shutdown deadline: the run loop has no readiness handshake to report, and the writer lock is released by the OS on death, so a manager that kills a slow stop loses nothing it needs a heuristic to recover.

## Consequences

**Positive**

- The stop a service manager actually sends is now a clean shutdown on every platform: the SIGTERM lifecycle is proven by a test that spawns the shipped apphost, signals it, and asserts exit 0 and a freed writer lock.
- The registration an operator applies is generated from the same argument surface the agent runs with, so the unit cannot drift from the CLI the way a hand-maintained template would, and it is inspectable before it touches the system.
- No framework was adopted: the change is three small types in the Agent host and one package for the Windows SCM handshake.

**Negative**

- The Windows SCM lifecycle and the launchd lifecycle cannot run on this project's Linux CI. Their *testable* parts — the artifact generation, and on Windows the adapter's cancel-on-stop path — are unit-tested; the live Start/Stop handshake through a real Service Control Manager and a real launchd is verified manually. This is stated rather than hidden: a green CI run does not claim to have exercised the Windows or macOS service lifecycle.

  > **Amended 2026-12 ([Amendment 1](#amendment-1-2026-12--the-scm-lifecycle-is-tested-and-a-failure-says-so)).** CI's Windows runner has a live SCM and runs elevated, so the Windows lifecycle is now tested there: started and stopped through the SCM, as `install` prints its registration. The launchd lifecycle is still verified by hand.

  > **Amended 2026-12 ([Amendment 4](#amendment-4-2026-12--systemds-lifecycle-is-tested-and-a-paths--and--survive-the-unit)).** systemd's lifecycle was not run either: the SIGTERM test signals the apphost directly. CI's Linux runner now runs the agent under a live systemd, as root, from the unit `install` prints.

  > **Amended 2026-12 ([Amendment 5](#amendment-5-2026-12--the-launchd-lifecycle-is-tested-and-the-definition-names-the-runtime)).** The launchd lifecycle is no longer verified by hand: CI's macOS runner runs the agent under a live launchd, as root, from the LaunchDaemon `install` prints. All three managers' lifecycles now run in CI.
- Service-context detection on Windows uses `Environment.UserInteractive`, the same signal the framework's own helper falls back to. If a deployment ever defeats it, the sturdier parent-process check is the documented replacement.

  > **Amended 2026-12 ([Amendment 2](#amendment-2-2026-12--the-scm-is-told-apart-by-being-the-parent)).** It was defeated by every headless launch: a scheduled task's, a remote shell's and any other window station without a desktop is no more interactive than a service's. The parent-process check replaced it.
- Self-contained/single-file publishing and signed installers are still ahead (roadmap Phase 4); the generated artifacts reference whatever executable path is deployed, framework-dependent or not.

  > **Amended 2026-12 ([Amendment 6](#amendment-6-2026-12--a-definition-runs-the-agent-not-the-host-that-loaded-it)).** "Whatever executable path is deployed" was taken from the process that ran `install`. When that process was the dotnet host, the definition started the host and not the agent. It names the agent now.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-08 | Accepted | The agent hosts under systemd, launchd and the Windows SCM over the existing cancellation token; `install` generates the registration artifact for each. ADR-0028 stopped at the boundary; this carries the process across it. |
| 2026-09 | Amended | The out-of-band provisioning step is `setup`, not `unlock`; the printed guidance names it |
| 2026-12 | Amended | [Amendment 1](#amendment-1-2026-12--the-scm-lifecycle-is-tested-and-a-failure-says-so): the Windows SCM lifecycle is tested on CI's Windows runner, and an agent that ends on its own sets the exit code the SCM records, so a failure is no longer recorded as a clean stop. `Agent/WindowsServiceHost`; `Hosts.Tests/AgentWindowsServiceTests` |
| 2026-12 | Amended | [Amendment 2](#amendment-2-2026-12--the-scm-is-told-apart-by-being-the-parent): the SCM is told apart by being the process's parent, in session 0, not by a window station that is not interactive, so an agent started headless by anything else runs its verb as at a console. `Agent/WindowsServiceHost`; `Hosts.Tests/AgentWindowsServiceTests` |
| 2026-12 | Amended | [Amendment 3](#amendment-3-2026-12--a-windows-service-runs-as-its-own-virtual-account): `install` registers a Windows service named no account as its own virtual account, which has no password, and grants it the state directory and the archives root before it starts; `setup` is run elevated first. `Agent/ServiceUnit`; `Hosts.Tests/ServiceUnitTests`; `Hosts.Tests/AgentWindowsServiceTests` |
| 2026-12 | Amended | [Amendment 4](#amendment-4-2026-12--systemds-lifecycle-is-tested-and-a-paths--and--survive-the-unit): the systemd lifecycle is tested on CI's Linux runner, as root, from the unit install prints; a path's dollar and percent signs are written as their literals, where systemd expanded them and ran the agent on another directory. `Agent/ServiceUnit`; `Hosts.Tests/ServiceUnitTests`; `Hosts.Tests/AgentSystemdServiceTests` |
| 2026-12 | Amended | [Amendment 5](#amendment-5-2026-12--the-launchd-lifecycle-is-tested-and-the-definition-names-the-runtime): the launchd lifecycle is tested on CI's macOS runner, as root, from the LaunchDaemon install prints; a definition for this platform names the shared runtime the agent runs on, which a service did not find unless it was where the apphost looks unaided. `Agent/ServiceUnit`; `Hosts.Tests/ServiceUnitTests`; `Hosts.Tests/AgentInstallVerbTests`; `Hosts.Tests/AgentLaunchdServiceTests` |
| 2026-12 | Amended | [Amendment 6](#amendment-6-2026-12--a-definition-runs-the-agent-not-the-host-that-loaded-it): a definition names the agent's own apphost where one sits beside its assembly, else the host that loaded it running the agent's assembly, where it named whatever process ran install, the dotnet host's own run among them. `Agent/ServiceUnit`; `Agent/AgentHost`; `Hosts.Tests/ServiceUnitTests`; `Hosts.Tests/AgentInstallVerbTests` |
| 2026-12 | Amended (related) | [ADR-0072 Amendment 5](0072-snapshot-based-capture.md#amendment-5-2026-12--the-helpers-service-definitions-and-its-log): `install` gains a second service. With --snapshot-helper it prints the snapshot helper's definition for each manager, made by this record's builders: root or LocalSystem, admitting the account the agent's definition runs as, never applied, and tested live under systemd, launchd and the SCM. The SCM is told apart by `Domain/ServiceControlManager`, which the agent's host and the helper's both ask. `Agent/ServiceUnit`; `Agent/AgentHost`; `Agent/WindowsServiceHost`; `SnapshotHelper.Tests/SnapshotHelperDefinitionTests`; `SnapshotHelper.Tests/SnapshotHelperSystemdServiceTests` |

## Amendment 1 (2026-12) — the SCM lifecycle is tested, and a failure says so

**Requirements:** FR-SVC-008 (amended: a service under the SCM records how its agent ended), FR-SVC-002

### Context

The Negative consequences said the Windows SCM lifecycle could not run on this project's Linux CI. CI has since gained a Windows runner. It has a live SCM and runs elevated, as the local destination's FAT32 and exFAT contract tests already rely on.

Reading `WindowsServiceHost` to write those tests found that it never set `ServiceBase.ExitCode`. The SCM records a service's exit code, not its process's, so every stop was recorded as clean, exit code 0, however the agent ended. That includes an agent refused at start by a log level nobody recognises, and a second service refused the writer role another holds. Nothing told the operator but the agent's own log, and a recovery action set on non-crash failures could not see one.

There was also a race behind it. ServiceBase reports the running state once `OnStart` returns, without asking whether the service has stopped since. An agent that ended before then and stopped the service at once could have its stop overwritten by a running state the process no longer backed.

### Decision

- **An agent that ends on its own sets the exit code first.** The code is the agent's own: 0 for a clean end, such as a `--once` pass, and the code it returned otherwise. It is 1 when the agent threw instead of returning one. The SCM reads the code as a Win32 error, so its event-log text is Windows' wording for that number, not the agent's; the agent's log says why.
- **An agent that ended before `OnStart` returns fails the start.** `OnStart` throws, which is how ServiceBase reports a failed start, and it reports the exit code set first. `Run` takes back the exception ServiceBase throws again once its dispatcher returns.
- **An agent that ends after the start waits for the SCM to hold it.** It waits until the SCM reports the service running, for up to 30 seconds, then stops the service. To ask the SCM, the host no longer names itself: a process that runs one service is told its name by the SCM as it starts.
- **The lifecycle is tested on CI's Windows runner.** `Hosts.Tests/AgentWindowsServiceTests` registers the agent by the `sc.exe` commands `install` prints, run verbatim, and drives it through the SCM. Its tests skip anywhere else.

### Consequences

- An agent refused at start, or refused the writer role, is a stopped service with exit code 1 in `sc query` and a failure in the event log, where it read as a clean stop.
- The SCM's own stop is unchanged: exit code 0, and the writer role and the pipe are free for the next start.
- The launchd lifecycle is still verified by hand.

  > **Amended 2026-12 ([Amendment 5](#amendment-5-2026-12--the-launchd-lifecycle-is-tested-and-the-definition-names-the-runtime)).** It is tested on CI's macOS runner now.

### What this does not do

- **Set a recovery action.** The printed registration still sets none, as this record decided. An operator who sets one on non-crash failures now has failures for it to act on.
- **Give the SCM the agent's reason.** The exit code says that the agent failed, not why; its log says why.

**Built:** `Agent/WindowsServiceHost`:

- `Hosts.Tests/AgentWindowsServiceTests`, on CI's Windows runner, elevated:
  - registered as `install` prints it, the service starts and listens, the SCM's stop is clean with exit code 0, the pipe goes, and a second start listens again;
  - a run refused as it starts is a stopped service with exit code 1;
  - a second service on a state directory another holds is a stopped service with exit code 1, and the first runs on.

## Amendment 2 (2026-12) — the SCM is told apart by being the parent

**Requirements:** FR-SVC-008 (amended: a service-only installation can be provisioned headless)

### Context

The agent decided the Service Control Manager had started it when `Environment.UserInteractive` was false, and handed itself to `ServiceBase`. The Negative consequences named that as the weaker check, with the parent process as the replacement.

It was weaker in a way that mattered. A service's window station is not interactive, but nor is a scheduled task's, a remote shell's over SSH or WinRM, or that of anything else started without a desktop. Started that way, every verb went to `ServiceBase.Run`. Its dispatcher could not reach an SCM that never started it, so `ServiceBase` printed that a service cannot be started from the command line, and the agent exited 0 having done nothing. `setup` and `install`, run over a remote shell to provision a service-only machine, said nothing and did nothing.

### Decision

**The SCM is the process's parent.** The agent asks Windows which process started it. It hands itself to `ServiceBase` only when that is `services`, the SCM's own process, in session 0. Every other start takes the console path, whatever its window station. A parent that has exited, or cannot be asked, is not the SCM, which outlives every service it starts.

### Consequences

- An agent started headless by anything but the SCM runs its verb, prints what it prints, and exits with its own code.
- An agent the SCM starts is handed to `ServiceBase` as before.
- The Agent project allows unsafe code, for the one call that asks Windows for the parent.

  > **2026-12 ([ADR-0072 Amendment 5](0072-snapshot-based-capture.md#amendment-5-2026-12--the-helpers-service-definitions-and-its-log)).** The call, and the rule it serves, moved to `Domain/ServiceControlManager`, so that the snapshot helper's host, which may not reference the agent, tells the SCM apart by the same rule. The Agent project no longer allows unsafe code.

**Built:** `Agent/WindowsServiceHost`:

- `Hosts.Tests/AgentWindowsServiceTests`, on CI's elevated Windows runner: `install` run by a scheduled task as LocalSystem in session 0 prints the registration and exits 0. The SCM-started tests of Amendment 1 hold that a service is still told apart.

## Amendment 3 (2026-12) — a Windows service runs as its own virtual account

**Requirements:** FR-SVC-008 (amended: `install` registers a Windows service that starts with nobody present and is reached by an administrator)

### Context

`install` registered a Windows service with no account, so the SCM ran it as LocalSystem, which holds every right on the machine. With `--user` it printed `obj= "<account>"` and no password, and an ordinary account's service does not start without one. The printed guidance said to run `setup` as the same account the service runs as, which no person can do for LocalSystem. [ADR-0222](0222-on-windows-the-local-binding-admits-the-services-account-and-the-administrators.md) let an administrator reach a service running as another account. This settles which account that is.

### Decision

- **A service named no account runs as its own virtual account,** `NT SERVICE\<name>`. Windows makes it for the service, it has no password, and it holds nothing but what it is granted.
- **The printed commands grant it what it needs.** After `sc.exe create` they run `icacls` on the state directory and on the archives root, granting the service's account modify, inherited by what each holds and will hold. They do this before `sc.exe start`. An account named with `--user` is granted the same way.
- **`setup` is run elevated first.** The guidance `install` prints on Windows says so. The grants then make what `setup` wrote readable to the service at boot. On systemd and launchd the guidance is unchanged.

### Consequences

- A default Windows installation starts with nobody present, as its own account rather than as LocalSystem, and an administrator's CLI or console reaches it ([ADR-0222](0222-on-windows-the-local-binding-admits-the-services-account-and-the-administrators.md)).
- The service reads and writes its state directory and archives root and nothing else of the machine's, beyond what every account may.
- `--user` with an ordinary account still needs that account's password added to the printed `sc.exe create`, as before.

**Built:** `Agent/ServiceUnit`; `Agent/AgentHost`'s `install` guidance:

- `Hosts.Tests/ServiceUnitTests`: the printed `sc.exe create` runs the service as `NT SERVICE\FallbackPlan`, and grants it the state directory and the archives root after it exists and before it starts; an account named is the one granted.
- `Hosts.Tests/AgentWindowsServiceTests`, on CI's elevated Windows runner: the service registered by the printed commands, run verbatim, runs as `NT SERVICE\<name>`, starts, listens, and an administrator reaches it, at each of two starts.

## Amendment 4 (2026-12) — systemd's lifecycle is tested, and a path's `$` and `%` survive the unit

**Requirements:** FR-SVC-008 (amended: the unit `install` prints runs the agent on the directories it names), FR-SVC-002

### Context

[Amendment 1](#amendment-1-2026-12--the-scm-lifecycle-is-tested-and-a-failure-says-so) tested the Windows lifecycle on a live SCM. systemd's lifecycle was never tested live. This record counted it as proven by two checks: the SIGTERM test, which signals the apphost directly, and the unit's text, checked as text. No systemd had read the unit, started the agent from it or stopped it. CI's Linux runner has a live systemd, but it runs the suite as an ordinary account, and registering a unit needs root.

Writing the tests found that the unit's command line was quoted against spaces and quotes only. systemd expands `$NAME`, `${NAME}` and its `%` specifiers in a command line, inside quotes as well as outside them. So when the path of a state directory or an archives root held a `$` or a `%`, the agent ran on a different directory. That agent listened where no client looked.

### Decision

- **`$` and `%` are written as their literals,** `$$` and `%%`, in every word of the command line.
- **systemd's lifecycle is tested on CI's Linux runner, as root.**
  - `Hosts.Tests/AgentSystemdServiceTests` takes the unit `install` prints. It writes the unit where `install`'s guidance says, runs the command the guidance gives, and drives the agent through systemd.
  - Every test class that registers a service with the operating system's service manager carries a `ServiceManager` category. CI runs those classes again, under `sudo`, in a step of their own.
  - They are skipped in the suite's own step, which does not run as root. They are also skipped wherever systemd is not the machine's service manager. Each skip states its reason.

### Consequences

- A state directory or archives root is the one the agent runs on, whatever `$` or `%` its path holds.
- systemd's stop is a clean shutdown with exit status 0, and the socket and the writer role are free for the next start.
- An agent refused as it starts, or refused the writer role that another unit holds, is a failure systemd records with exit status 1. The unit that holds the role keeps answering.
- The launchd lifecycle is still verified by hand.

  > **Amended 2026-12 ([Amendment 5](#amendment-5-2026-12--the-launchd-lifecycle-is-tested-and-the-definition-names-the-runtime)).** It is tested on CI's macOS runner now.

### What this does not do

- **Change the restart policy.** Under `Restart=on-failure`, systemd still restarts a refused agent every five seconds. Each attempt is refused again, and recorded.

**Built:** `Agent/ServiceUnit`, and CI's Linux step that runs the `ServiceManager` category as root:

- `Hosts.Tests/ServiceUnitTests`: a path's `$` and `%` are written as `$$` and `%%`.
- `Hosts.Tests/AgentSystemdServiceTests`, on CI's Linux runner, as root:
  - The unit `install` prints, applied as its guidance says, is enabled and started, and listens. systemd's stop is clean, with exit status 0, the socket goes, and a second start listens again.
  - An agent refused as it starts is a failure with exit status 1.
  - A second unit on a state directory another holds is a failure with exit status 1, and the first answers a client.
  - A state directory reached through a path holding `$HOME`, `%h` and `%%` is the one the agent listens for.

## Amendment 5 (2026-12) — the launchd lifecycle is tested, and the definition names the runtime

**Requirements:** FR-SVC-008 (amended: the definition `install` prints for systemd or launchd names the runtime the agent runs on), FR-SVC-002

### Context

[Amendment 4](#amendment-4-2026-12--systemds-lifecycle-is-tested-and-a-paths--and--survive-the-unit) left launchd as the one manager whose lifecycle was verified only by hand. CI's macOS runner has a live launchd, and the step Amendment 4 added runs its tests as root there too.

The first live run (CI run 47247301262) failed every LaunchDaemon test, and none of them because of launchd:

- The agent refused at start was recorded with last exit code 131, where its own code is 1. 131 is the apphost saying it found no .NET runtime.
- The other two never listened.

A framework-dependent apphost finds its runtime in one of three places: where `DOTNET_ROOT` says, at a registered install location, or at the platform's default place. The runner keeps its runtime in the home directory, which only `DOTNET_ROOT` points to. A LaunchDaemon starts with almost no environment, so the agent never ran. Any operator whose runtime is not where the apphost looks unaided would get the same daemon that never starts.

A systemd unit starts the same way. CI's Linux runner happens to keep its runtime at the default place, which is why Amendment 4's tests passed there.

### Decision

- **A definition for this platform names the shared runtime the agent runs on.**
  - `install` finds that runtime's root from where the runtime's own library lies, `<root>/shared/Microsoft.NETCore.App/<version>/`.
  - A systemd unit passes the root to the agent as `DOTNET_ROOT` with `Environment=`. The value is quoted, with `%` doubled, since systemd expands its specifiers there too.
  - A launchd job sets the same variable in its `EnvironmentVariables`.
- **A definition for another platform names none.** This machine's runtime is not the other machine's.
- **A self-contained agent also names none.** It carries its own runtime.
- **The launchd lifecycle is tested on CI's macOS runner, as root.** `Hosts.Tests/AgentLaunchdServiceTests` takes the LaunchDaemon `install` prints, writes it where `install`'s guidance says, loads it with the command the guidance gives, and drives the agent through launchd.

### Consequences

- A LaunchDaemon or systemd unit starts the agent on the runtime that printed it, wherever that runtime is.
- launchd's stop signal is a clean exit with code 0. The job's keep-alive then starts a second agent, which listens only once it holds the writer role the first gave back.
- Booting the job out stops it for good and frees the socket.
- An agent refused as it starts, or refused the writer role another job holds, is recorded with exit code 1. The job holding the role runs on, never restarted.
- All three managers' lifecycles are tested in CI, from the definitions `install` prints.

### What this does not do

- **Name the runtime for a Windows service.** The SCM runs a service with the machine's environment, where the runtime's installer registers its location. The printed `sc.exe` commands set no environment.
- **Follow the runtime when it moves.** The definition names the root it was printed on. A runtime moved elsewhere means printing and applying the definition again.

**Built:** `Agent/ServiceUnit` and `Agent/AgentHost`'s `install`:

- `Hosts.Tests/ServiceUnitTests`: given the runtime's root, the systemd unit sets `DOTNET_ROOT` with `Environment=`, quoted with `%` doubled, and the launchd job sets it in `EnvironmentVariables`. Given none, neither sets an environment.
- `Hosts.Tests/AgentInstallVerbTests`: `install` for this platform names the shared runtime the tests run on. For another platform it names none.
- `Hosts.Tests/AgentLaunchdServiceTests`, on CI's macOS runner, as root:
  - The LaunchDaemon `install` prints, written where its guidance says and loaded with its command, listens.
  - `launchctl kill SIGTERM` is a clean exit with code 0, after which the keep-alive's second agent listens on the writer role the first gave back.
  - `launchctl bootout` frees the socket.
  - An agent refused as it starts is recorded as last exit code 1.
  - A second job on a state directory another holds is recorded as last exit code 1, and the first answers a client, never restarted.

## Amendment 6 (2026-12) — a definition runs the agent, not the host that loaded it

**Requirements:** FR-SVC-008 (amended: the definition `install` prints runs the agent, however `install` itself was started)

### Context

`install` wrote the path of the process it ran in into every definition, and into its reminder to run `setup`. That process is the agent only when the agent's own apphost started it. An operator who ran `dotnet FallbackPlan.Agent.dll install` got a systemd unit whose command was `ExecStart="/usr/share/dotnet/dotnet" "run" "--archives" …`. That runs the dotnet CLI's own `run` command and never reaches the agent. The reminder named `dotnet setup`, which is no command at all. The launchd job and the Windows commands named the same host.

### Decision

- **The definition names the agent's apphost wherever one sits beside the agent's assembly,** whatever host loaded the agent. On Windows it is the `.exe` of the same name. A build produces the apphost by default, so this is the usual case.
- **Without an apphost, it names the host that loaded the agent, followed by the agent's assembly.** systemd's command line, launchd's program arguments and Windows' binPath all carry both words.
- **With neither beside it, it names the process itself,** as a single-file agent's is.
- **The `setup` reminder names the same command.**

### Consequences

- `dotnet FallbackPlan.Agent.dll install` prints a definition that starts the agent, as running the apphost does.
- An agent deployed without its apphost is still started by its host, given its assembly.

**Built:** `Agent/ServiceUnit` (`AgentCommand`, `ServiceUnitOptions.AgentAssembly`) and `Agent/AgentHost`'s `install`:

- `Hosts.Tests/ServiceUnitTests`:
  - the agent's command is its apphost where one sits beside its assembly, whatever host loaded it, and an `.exe` on Windows;
  - without an apphost, it is the host running the agent's assembly;
  - with neither, it is the process itself;
  - given the assembly, all three definitions run it through the host named.
- `Hosts.Tests/AgentInstallVerbTests`: `install` run in process, where the host is the test runner's, names the agent's apphost in the job and in the `setup` reminder alike.
