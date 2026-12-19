# Working in this repository

Short pointers to the conventions this repository enforces. The documents
they point at are the authority; this file just stops you learning them by
being refused.

## Build and test

```bash
dotnet build FallbackPlan.slnx -c Release
dotnet test  FallbackPlan.slnx -c Release
```

- `global.json` sets the SDK floor, not a pin: CI builds with the newest 10.0
  SDK, and a web session installs the same at start
  (`.claude/hooks/session-start.sh`). Check `dotnet --version` before a
  pre-push build — an older SDK misses analyzer findings CI fails on.
  **Warnings are errors** — analyzer findings (CA1822, CA1873, CA2263, …) fail
  the build, including in tests.
- MSTest ([ADR-0032](docs/adr/0032-mstest-as-the-test-framework.md)). House
  idioms: `Assert.ContainsSingle(collection)`, `Assert.HasCount(n, c)`,
  `Assert.Contains(substring, value, StringComparison.Ordinal)`,
  `Assert.IsInstanceOfType<T>(value, out var typed)`,
  `Assert.ThrowsExactly<T>(...)`.
- Every test project but PerformanceTests runs its classes concurrently
  ([ADR-0032](docs/adr/0032-mstest-as-the-test-framework.md) amendments),
  and a new one gets the same `Parallelism.cs`. On CI only Hosts.Tests and
  Web.DomTests do: the test step waits for Hosts.Tests alone, and the browser
  suite has a job of its own (`tests/off-critical-path.runsettings`). A test
  that shares process state (an environment variable a host reads, a
  process-wide listener or culture, an assertion about real durations) runs
  alone: `[DoNotParallelize]`, with the reason beside it. Nothing else should.
  The product's test hooks (`ServiceRuntime.ArchiveFormatVersion`,
  `FanOut.ReadBackBudget`, `DirectGateway.AvailableBytesInFlow`) belong to
  the flow that sets them, so set one before starting the runtime it is for,
  and it needs no marker.
- A Debug build allows a local destination on its set's drive, which a
  Release build refuses ([ADR-0051](docs/adr/0051-local-destination-placement.md)
  Amendment 2). A test that depends on either answer says which it means
  with `ServiceOptions.SameDrivePlacementOverride`, as
  `Hosts.Tests/LocalPlacementTests` does.
- **Tests first.** Fixes and features start with named failing tests; a
  compile error against a not-yet-written API counts as the red.

## Generated code and checkers

- After editing any `.resx`: `python3 eng/generate-resources.py` — the
  `Strings.g.cs` accessors and the pseudo-localised `Strings.qps-ploc.resx`
  beside each resx are generated, and CI checks they match
  ([ADR-0031](docs/adr/0031-exception-messages-are-resources.md)).
- Before committing doc or test-comment changes, run all four:

  ```bash
  python3 eng/check-requirements.py    # requirement IDs, traceability, test citations
  python3 eng/check-adr-status.py      # ADR table, status legend, code citations
  python3 eng/check-proofs.py          # proof-obligation states, proof citations, gap ids
  python3 eng/check-links.py           # every relative link and anchor resolves
  ```

  `check-requirements.py --drift` / `--audit` are advisory extras worth
  reading when touching tests or the matrix.

## The documentation culture

- Decisions live in `docs/adr/`. A superseded or amended ADR is never
  edited silently: it gains a dated **amendment section**, a scoped
  blockquote at the affected section, and/or a **status-history row**
  pointing at the newer record (see ADR-0019 §6 or ADR-0034 for the shape).
  Every ADR must appear in `docs/README.md`'s index and in
  `docs/implementation-status.md`'s table, whose legend states are
  **Built / Partly built / Specified only / Applied**.
- Backticked tokens in implementation-status and ADR status rows are parsed
  as code citations by `check-adr-status.py` — they must name real
  projects/files/classes, so don't backtick ordinary words there. The Proof
  column of `docs/proof-obligations.md` is read the same way by
  `check-proofs.py`, which also holds each row's state to the legend
  (**Proved / Partly proved / Unproved / Open by decision**) and makes an
  Unproved row name the requirement that would carry the work.
- **Requirements** (`docs/requirements/functional.md`, `non-functional.md`)
  are numbered rows with acceptance criteria; behavior changes update or add
  rows (marked `**[new]**` / `**[amended]**`). The traceability matrix's
  Test column is fed by the requirement IDs **test class doc comments
  cite** — a test that names no FR/NFR id is invisible to the tooling, so
  new suites should cite the requirements they establish (and use the exact
  phrase "does not establish FR-…" to disclaim one).
- Architecture docs (`docs/architecture/00`–`12`) each open with a
  **Built:** line; keep it true when landing structural change. Document 01
  is the normative glossary — new concepts get an entry there and one name
  everywhere.
- The client↔service contract is defined by `FallbackPlan.Api`
  (`ContractVersion.cs` carries the per-version changelog); bump the minor
  for additive wire changes, update the pin test in
  `Api.Tests/ConfigurationContractTests`, and mirror the entry in
  [specifications/command-contract](specifications/command-contract/README.md).

## Style

- Commit messages are long-form narrative: what changed, why, and what the
  reader of `git log` needs that the diff doesn't say. No model identifiers
  in committed artifacts.
- Code comments state constraints the code can't; they never narrate the
  diff. Third-party backup products are never named anywhere in the
  repository ([docs/naming-and-attribution.md](docs/naming-and-attribution.md)).
- A documentation comment carries one `<summary>`, on the member it
  describes. A new member goes above or below another's comment, never
  between the comment and its member;
  `ArchitectureTests/DocumentationCommentTests` fails on a second summary.
