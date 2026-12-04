# ADR-0225 — A peer connection not established within thirty seconds is not reachable

**Status:** Accepted
**Date:** 2026-12
**Requirements:** FR-DEST-003 (amended: a destination whose address accepts and never answers is unavailable once the establishment deadline passes, so its gap is recorded and its next sync runs), FR-SVC-004 (a connection that never authenticates ends itself and nothing else)
**Related:** [peer-protocol 02 §4.1](../../specifications/peer-protocol/02-session.md#41-establishment-deadline) (the deadline as the protocol states it), [ADR-0030](0030-peer-identity-and-pairing.md) (identity and the session handshake), [ADR-0029](0029-pipeline-and-service-concurrency.md) (the transfer lane: one queued-or-running sync per pair), [architecture 09 §2](../architecture/09-replication-and-peers.md#2-transport), [threat model T-7](../threat-model.md#t-7-malicious-or-malformed-protocol-input)

**Built:**
- The deadline: `Protocol/PeerTlsConnection` holds it, thirty seconds, and puts it on the dial and its TLS handshake, and on the TLS accept.
- The session: `Protocol/PeerSessionDriver` puts it on authentication and the hello, dialled or accepted, and on the opening frame a listener waits for.
- The listener: `Agent/RemoteServiceListener` reads a connection's opening frame through it.
- The tests:
  - `Protocol.Tests/PeerEstablishmentDeadlineTests`: a dial to an address that accepts and never answers, a TLS accept of a dialler that never speaks, and a session handshake, dialled or accepted, whose other end finished TLS and then fell silent, each end as an I/O failure naming the deadline; a caller's own cancellation is still a cancellation; the deadline is thirty seconds where no flow has set one.
  - `Hosts.Tests/PeerEstablishmentDeadlineTests`: a sync to an address that accepts and never answers is recorded unavailable with the deadline named, twice, so the pair's next sync ran; the listener ends a dialler that never speaks, before TLS and after it, and logs why.

---

## Context

Nothing bounded how long establishing a peer connection could take. The dial, the TLS handshake, the authentication and the hello each waited on the other end for as long as the caller's cancellation token lived.

For an address with nothing listening that was harmless: the connection is refused, and the sync records the pair unavailable. An address where something accepts the connection and never answers is different. A peer's machine might have a different program on that port, a middlebox might accept for it, or the peer's process might be wedged. The dial then waits until the service stops. While it waits:
- the pair's job identity stays taken, so every later sync of the pair, the scheduler pass's included, is coalesced into the one that never ends ([ADR-0029](0029-pipeline-and-service-concurrency.md)'s transfer lane);
- the pair's row keeps whatever it last said, which can be in sync, for a destination nothing has reached since.

FR-DEST-003 asks that an unavailable destination's gap be recorded and closed when it returns. Neither can happen while the sync that would record it is still waiting.

The alternate-site test met exactly this on a Windows CI runner (PR #423). Site B's released port went to a process that accepted the connection and did not speak TLS, and the outage-era sync waited out the test's three minutes with the row still saying in sync.

On the accepting side the same gap meant a connection that never spoke held a task and a socket until the listener stopped.

## Decision

### 1 Each step of establishment has thirty seconds

A connection is given up when one of these steps has not completed within thirty seconds of its start:
- the dial: the TCP connect and the TLS handshake, under one deadline;
- the TLS accept;
- the session handshake, dialled or accepted: authentication and the hello, under one deadline ([02 §3, §4](../../specifications/peer-protocol/02-session.md#4-session-establishment));
- a listener's wait for a connection's opening frame, which decides whether it carries a pairing or a session ([ADR-0030 Amendment 4](0030-peer-identity-and-pairing.md#amendment-4-2026-08--the-invite-authenticated-ceremony-pairing-without-two-humans-present-at-once)).

The steps are separate: a dialler waits at most a minute in all before its session is open or given up.

### 2 Expiry is an I/O failure, and nothing is refused

The deadline throws an I/O failure. Its message says which step did not complete and names the deadline: "The TLS handshake did not complete: nothing answered within 30 s." A dialler already reads an I/O failure as a peer not reachable, so the fan-out records the pair unavailable, a restore says the peer is not reachable, and the pair's job identity is let go.

Nothing is sent to the other end. A refusal ([02 §8](../../specifications/peer-protocol/02-session.md#8-errors-and-refusal)) is a reason told to a peer that is listening; this one is not.

On the accepting side the listener ends that one connection and logs why, as it does for a handshake that failed.

### 3 A caller's cancellation is still a cancellation

The deadline is linked to the caller's token, not in place of it. A stop, or a person cancelling, ends the step as a cancellation, as before, and is never reported as a peer not reachable.

### 4 Why thirty seconds

A working handshake completes in well under a second on any link a peer is reached over: TCP and TLS 1.3 cost two or three round trips, and even a satellite link's round trip is under a second. Thirty seconds leaves a loaded machine room, and it is short enough that a pair stuck on a silent address is noticed within a pass.

It also bounds the platforms' own connect timeouts. A connect whose packets are dropped fails on its own after about 21 seconds on Windows and about two minutes on Linux, and this deadline makes both thirty. It matches the connect timeout the S3-compatible store already uses (`Storage.S3/S3ObjectStore`).

The deadline is not a setting. A test shortens it for its own flow, as the agent's other test hooks are shortened, and nothing in production does.

## Consequences

**Positive**
- An address that accepts and never answers costs a pair thirty seconds, not the rest of the service's life. The row says unavailable, with the deadline named, and the pair's next sync runs.
- A stuck dial no longer hides behind a row that says in sync.
- A listener lets go of a connection that never speaks, before TLS or after it.

**Negative**
- A peer whose handshake genuinely takes longer than thirty seconds is reported not reachable. No link the product supports is that slow.
- A stranger can still open many connections within thirty seconds. This bounds how long each is held; it is not a limit on how many.

## Alternatives considered

- **An idle timeout on every read of a session.** It would also catch a peer that goes silent mid-transfer. But a direction of a session can be idle for a long time legitimately: a paced transfer waits on its byte rate, and a peer computing a proof over a large blob says nothing until it is done. That needs a keepalive the protocol does not have. Silence after a session is open is held to the caller's token, and a stop still ends it.
- **TCP keepalive.** It detects a peer that has gone, not one that is there and says nothing.
- **A setting.** Nobody should need to change it, and one can be added if a deployment shows otherwise.

## What this record does not do

- **Bound a session once it is open.** A transfer, a challenge or a retrieval that stops mid-way is ended by its caller's cancellation, as a drill's is at the stop.
- **Bound a pairing ceremony past its opening frame.** An interactive pairing waits on two people, and an invite's redemption is a short machine exchange after the frame this deadline covers.
- **Limit how many connections a listener accepts.**

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted | Each step of establishing a peer connection, the dial and its TLS, the TLS accept, the session handshake and a listener's wait for the opening frame, is given up after thirty seconds as an I/O failure naming the deadline; a dialler reads it as a peer not reachable. `Protocol/PeerTlsConnection`; `Protocol/PeerSessionDriver`; `Agent/RemoteServiceListener` |
