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
- The establishment limit ([Amendment 1](#amendment-1-2026-12--a-listener-holds-at-most-sixty-four-connections-not-yet-established-eight-from-one-source)): `Agent/EstablishmentLimit` and `Agent/RemoteServiceListener`, held by `Hosts.Tests/PeerEstablishmentLimitTests`.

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

  > **2026-12 ([Amendment 1](#amendment-1-2026-12--a-listener-holds-at-most-sixty-four-connections-not-yet-established-eight-from-one-source)).** A listener now holds at most sixty-four connections not yet established, eight of them from one source, and closes any past that as it arrives.

## Alternatives considered

- **An idle timeout on every read of a session.** It would also catch a peer that goes silent mid-transfer. But a direction of a session can be idle for a long time legitimately: a paced transfer waits on its byte rate, and a peer computing a proof over a large blob says nothing until it is done. That needs a keepalive the protocol does not have. Silence after a session is open is held to the caller's token, and a stop still ends it.
- **TCP keepalive.** It detects a peer that has gone, not one that is there and says nothing.
- **A setting.** Nobody should need to change it, and one can be added if a deployment shows otherwise.

## What this record does not do

- **Bound a session once it is open.** A transfer, a challenge or a retrieval that stops mid-way is ended by its caller's cancellation, as a drill's is at the stop.
- **Bound a pairing ceremony past its opening frame.** An interactive pairing waits on two people, and an invite's redemption is a short machine exchange after the frame this deadline covers.
- **Limit how many connections a listener accepts.**

  > **Built 2026-12 ([Amendment 1](#amendment-1-2026-12--a-listener-holds-at-most-sixty-four-connections-not-yet-established-eight-from-one-source)).** Connections not yet established are limited, in all and from one source. Open sessions are not: each is a paired peer's, and pairing already bounds how many there are.

## Amendment 1 (2026-12) — a listener holds at most sixty-four connections not yet established, eight from one source

**Requirements:** FR-SVC-004 (amended: what a party that never authenticates can hold of a listener is bounded, and one past the bound is closed as it arrives, said so in the log)

### Context

The deadline bounded how long a connection that never authenticates is held, and left how many unbounded ("What this record does not do"). A listener accepted every connection it was offered, and each held a socket, a task and TLS state until its deadline. A stranger opening connections faster than thirty seconds lets them go held as many as the process had descriptors for. Running out of descriptors would also stop the service opening a file or a catalogue, which matters more than its listener. The threat model said so under [T-7](../threat-model.md#t-7-malicious-or-malformed-protocol-input).

### Decision

**1. A connection holds a place until it is established.** It takes its place as it is accepted, before anything is read from it. It lets the place go once its session is open, or when it ends, whichever comes first. An invite pairing keeps its place until its ceremony ends: a dialler without a pending invite is refused on its offer, so only one holding the invite's code keeps a place past it.

**2. A listener holds sixty-four places, and eight of them from one source.** A source is:
- an IPv4 address, whether or not it arrives mapped into IPv6;
- the sixty-four-bit prefix of an IPv6 address, which is what one network is given.

Counting IPv6 by the whole address would give one network as many shares as it has addresses.

**3. An arrival with no place is closed as it arrives.** The listener closes it before TLS and sends nothing, as the deadline does. Its dialler meets a TLS handshake that read nothing, an I/O failure it already reads as a peer not reachable. So a sync to a full listener records the pair unavailable, and the next pass tries again.

**4. The log says so twice, not once an arrival.** The first arrival the listener closes is logged at Warning (event 3716), saying whether its source or the listener was full. The arrivals closed after it are not logged one by one. When the listener next holds a connection, it says how many it closed meanwhile (event 3717). Neither line names an address.

**5. Why these numbers.** A working handshake holds its place for well under a second, so a source at eight is either eight peers establishing in the same second or a party holding places on purpose. Sixty-four is eight such sources. It is far more than the peers a listener serves establish at once, even when their schedules align on the hour. A place costs a socket, a task and a TLS handshake's state, tens of kilobytes, so sixty-four of them are nothing to the process.

The numbers are not settings, for the same reason the deadline is not.

### Consequences

- A party that never authenticates holds at most eight places from one address, for thirty seconds a step, and at most sixty-four from many. Past that its connections cost the listener an accept and a close.
- Sources that fill every place keep a paired peer out while they hold them. The peer's syncs read unavailable, and the pair's gap is recorded and closes when they stop. That is what a flood costs, and the limit makes the cost the listener's alone: without it, the descriptors the flood held were the whole service's.
- Several peers behind one address share one source's eight places. They each hold one for under a second, so eight is room enough unless all of them dial in the same second.

### Alternatives considered

- **Leave arrivals queued in the listen backlog instead of closing them.** The backlog's sixteen fill in moments, and the system then turns away arrivals of every source alike, a paired peer's among them, with nothing logged.
- **Drop arrivals at random as the listener fills.** This sheds load more evenly under a flood from many sources. A per-source share already keeps one source from crowding out the rest, and a limit that closes the same arrival every time is one a test can hold.
- **Limit open sessions too.** Every open session belongs to a paired peer, and the operator chose how many of those there are.

### What this does not do

- **Tell a paired peer from a stranger before TLS.** Nothing on the wire says who a dialler is until authentication, so a peer's dial counts against its source like any other.
- **Remember a source between floods.** A source that let its places go has its eight again; nothing is banned.

**Built:** `Agent/EstablishmentLimit` and `Agent/RemoteServiceListener`. `Hosts.Tests/PeerEstablishmentLimitTests` holds that:
- the limits are eight and sixty-four;
- a ninth connection from one address is closed as it arrives and reads not reachable, while the eight it found are still held, and the listener logs why;
- room let go is the next arrival's, and the listener then says how many it closed meanwhile;
- a session once open holds none of its address's room;
- a sixty-fifth connection, from an address holding none, is closed as it arrives, on Linux and Windows, which answer on every loopback address;
- an IPv4 address mapped into IPv6 is the same source as itself, and an IPv6 address is its sixty-four-bit prefix.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted | Each step of establishing a peer connection, the dial and its TLS, the TLS accept, the session handshake and a listener's wait for the opening frame, is given up after thirty seconds as an I/O failure naming the deadline; a dialler reads it as a peer not reachable. `Protocol/PeerTlsConnection`; `Protocol/PeerSessionDriver`; `Agent/RemoteServiceListener` |
| 2026-12 | Amended | [Amendment 1](#amendment-1-2026-12--a-listener-holds-at-most-sixty-four-connections-not-yet-established-eight-from-one-source): a listener holds at most sixty-four connections not yet established, eight from one source (an IPv4 address, or an IPv6 address's sixty-four-bit prefix), and closes one past either as it arrives, before TLS; it logs the first it closes and, once it holds one again, how many it closed. `Agent/EstablishmentLimit`; `Agent/RemoteServiceListener`; `Hosts.Tests/PeerEstablishmentLimitTests` |
