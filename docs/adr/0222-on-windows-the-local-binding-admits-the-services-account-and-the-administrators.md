# ADR-0222 — On Windows the local binding admits the service's account and the administrators

**Status:** Accepted
**Date:** 2026-12
**Requirements:** FR-SVC-003 (amended: on Windows the pipe admits the service's account and the local administrators, and a client takes for the service only a pipe a privileged account or itself owns)
**Related:** [ADR-0028](0028-service-boundary-and-deployment-topologies.md) §5 (the local binding, authenticated by the operating system), [ADR-0033](0033-hosting-under-an-os-service-manager.md) (the service under the Windows SCM), [ADR-0045](0045-client-authentication.md) (a person signs in on the connection), [threat model T-16](../threat-model.md#t-16-local-privilege-boundaries)

**Built:**
- The pipe: `Api/Transport/LocalEndpoint` says who a service's pipe admits, and `Api/Transport/LocalServiceListener` creates each instance with it rather than with the same-user flag.
- The client: `Api/Transport/LocalServiceClient` opens the pipe with the right to read its owner, and refuses a pipe whose owner could not be the service.
- The tests:
  - `Api.Tests/LocalPipeAccessTests`, on Windows: the pipe admits the service's account and the administrators, refuses the network, and names nobody else; a client takes for the service a pipe it, an administrator, the system, LocalService, NetworkService or a service's own account owns, and no other.
  - `Hosts.Tests/AgentWindowsServiceTests`, on CI's elevated Windows runner: a service running as LocalSystem is reached by the administrator the test runs as, and its pipe, read from the pipe itself, admits LocalSystem and the administrators, and refuses the network.

---

## Context

[ADR-0028](0028-service-boundary-and-deployment-topologies.md) §5 makes the local binding a Unix domain socket or a named pipe, authenticated by the operating system: whoever the permissions admit may connect. On Windows the permissions were the pipe's same-user flag. The service created each instance admitting only its own account, and the client took a pipe only if its own account owned it.

That held while the service and the person at the console were one account. [ADR-0033](0033-hosting-under-an-os-service-manager.md) registers the service with the SCM, and its default account is LocalSystem, which is no person's. So on a default Windows installation no CLI or console a person ran could reach the service: the client refused a pipe the system owned, and the pipe refused every account but the system. The threat model's T-16 expected the opposite: the UI user and the service run at different privilege levels.

Testing the service under a live SCM (ADR-0033 Amendments 1 and 2) made this plain.

## Decision

### 1 The pipe admits the service's account and the administrators

Each instance is created with an access list of three entries:
- the account the service runs as, which holds the pipe;
- the local administrators, who may connect and read and write;
- a denial to any logon over the network, so the pipe is local whatever an administrator's account could reach remotely.

No one else is named. A standard user who is not the service's account cannot connect.

Admitting an administrator adds no reach. An administrator already reaches everything the service's account holds, its state directory and its write credential among them. What a person may do once connected is still decided inside the connection: they sign in (ADR-0045), and a session's role governs each command.

### 2 A client takes for the service only a pipe a privileged account or itself owns

The pipe's owner is whoever created it first. A client opens the pipe with the right to read its owner. It refuses a pipe whose owner is anything but:
- its own account, or the owner its token gives what it creates (the administrators, for an elevated process);
- the system, LocalService or NetworkService;
- the administrators;
- a service's own account, `NT SERVICE\<name>`, whose identifiers sit under S-1-5-80.

A pipe any other account owns was created by a process no more privileged than a standard user's. Taking it for the service would hand that process a person's sign-in. The refusal names the pipe and its owner.

The client's impersonation level is unchanged, so the service still reads who called (T-16).

### 3 Nothing else changes

POSIX keeps ADR-0028's owner-only socket. The remote binding is unchanged. The service still identifies a caller for its log, not to authorise them.

## Consequences

**Positive**
- An elevated CLI or console reaches a service running as LocalSystem, or as any account other than its own.
- A pipe a standard user created before the service started is refused by every client, where the same-user flag refused it only by accident of who owned it.

**Negative**
- On Windows a person who is not an administrator, and is not the service's account, cannot reach the service. That person must elevate. A service run by a person as their own account, outside the SCM, admits them as before.
- An administrator's process, or a service's, could create the pipe before the service and be taken for it. Such a process already holds more than a sign-in would give it.

## Alternatives considered

- **Keep the same-user rule and run the service as the person's account.** It needs that account's password in the registration, and leaves the service unreachable to anyone else who administers the machine.
- **Admit the interactive users.** Any person logged on at the console could then connect, and the pipe would rely on the sign-in alone where the operating system can do better.
- **A per-installation group of operators.** It is the finer rule, and it needs a group made and kept by the installer. The administrators already exist on every machine.

## What this record does not do

- **Change the account the service runs as.** `install` still registers LocalSystem by default, and running the service as its own virtual account is the next record's.

  > **2026-12: done ([ADR-0033 Amendment 3](0033-hosting-under-an-os-service-manager.md#amendment-3-2026-12--a-windows-service-runs-as-its-own-virtual-account)).** `install` registers a Windows service as its own virtual account and grants it its directories.
- **Change POSIX.** The socket stays owner-only.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted | On Windows the pipe admits the service's account and the administrators and refuses the network, and a client takes for the service only a pipe a privileged account or itself owns. `Api/Transport/LocalEndpoint`; `Api/Transport/LocalServiceListener`; `Api/Transport/LocalServiceClient` |
| 2026-12 | Amended (related) | [ADR-0033 Amendment 3](0033-hosting-under-an-os-service-manager.md#amendment-3-2026-12--a-windows-service-runs-as-its-own-virtual-account): the service's account, where none is named, is its own virtual account, `NT SERVICE\<name>`, which an administrator now reaches |
| 2026-12 | Accepted (related) | The listener makes its next pipe instance before it hands on the one a client took. A pipe exists only while an instance does, so an accept loop held up by a busy machine left the name with no free instance, or none at all once the last client had gone, and a command run a moment after another was told no service was listening. `Api/Transport/LocalServiceListener`; `Api.Tests/LocalPipeListenerTests` |
| 2026-12 | Accepted (related) | A client that takes the instance offered ahead and leaves it before the accept loop comes back to it no longer ends the loop. The wait on that instance reports ERROR_NO_DATA, which ended the loop and left the service listening on nothing until it restarted; the loop now offers a new instance and lets the left one go. The previous row's change had widened the gap this needs. `Api/Transport/LocalServiceListener`; `Api.Tests/LocalPipeListenerTests` |
