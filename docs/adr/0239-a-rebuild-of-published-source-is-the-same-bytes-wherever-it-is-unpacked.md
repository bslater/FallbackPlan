# ADR-0239 — A rebuild of published source is the same bytes wherever it is unpacked

**Status:** Accepted (built)
**Date:** 2026-12
**Requirements:** NFR-REL-008 (the recovery tool buildable from published source, the build verified reproducible), NFR-SUP-003 (an independent rebuild produces identical artifacts)
**Related:** [ADR-0021](0021-consume-bodu-via-committed-package-feed.md) (the tree builds from its source archive, which the `archive-build` job holds), [ADR-0014](0014-format-versioning-and-stability.md) (a recovery tool for every supported format), [architecture 08 §5](../architecture/08-restore-and-recovery.md#5-emergency-recovery)

**Built:** a build with `ContinuousIntegrationBuild` set maps the tree's root to `/_/` where source control does not name it, from a `SourceRoot` item in `Directory.Build.props` for a tree with no `.git`. `ArchitectureTests/ReproducibleBuildTests` copies the tree as its source archive to two paths of different length and depth, builds the recovery tool from each, and holds every file of the two outputs to the same bytes. It runs wherever the suite runs: on Linux, macOS and Windows in the build matrix, in the source-archive job and in the locale job. Since [Amendment 1](#amendment-1-2026-12--every-program-under-src-is-rebuilt-in-the-source-archive-job), the source-archive job also rebuilds every project under `src` from two copies and holds all of their files to the same bytes.

---

## Context

[Architecture 08 §5](../architecture/08-restore-and-recovery.md#5-emergency-recovery) says source and reproducible release artifacts are published for every major format version, and stay buildable for as long as that version is supported. [NFR-REL-008](../requirements/non-functional.md) asks for the recovery tool's build to be verified reproducible, and [NFR-SUP-003](../requirements/non-functional.md) for an independent rebuild to produce identical artifacts. Until now both had no test.

`Directory.Build.props` already asked for a deterministic build: `Deterministic` always, and `ContinuousIntegrationBuild` where `CI` is set. A build of the recovery tool tells what that buys.

- **From a clone, at two paths, it is the same bytes.** Two worktrees of one commit built the recovery tool with `ContinuousIntegrationBuild` set. Every file of the two outputs matched.
- **From the source archive, at two paths, it was not.** The same commit, taken with `git archive` and unpacked at two paths, built 14 files that differed: every assembly of this repository's and its symbols. Each assembly named the absolute path of its symbol file, and each symbol file the absolute paths of its sources. The packages from nuget.org, the satellite assemblies, the documentation files, the dependency manifests and the apphost matched.

The cause is how `ContinuousIntegrationBuild` maps paths. It maps a path to `/_/` only beneath a `SourceRoot` item, and only source control supplies one. In a clone, git names the repository's root. In an archive there is no `.git`, so nothing is mapped, and every path the build embeds is wherever the archive was unpacked.

The archive is not a corner case. It is the shape [ADR-0021](0021-consume-bodu-via-committed-package-feed.md) made the tree build from, a "Download ZIP", and the `archive-build` job builds and tests that shape on every run. It is what a person with no git, and nothing but a release's source, would rebuild from.

## Decision

1. **The tree's root is a source root wherever `ContinuousIntegrationBuild` is set and source control will not name it.** `Directory.Build.props` adds a `SourceRoot` item for the directory it sits in, where that directory holds no `.git`. A build from an archive then maps its paths to `/_/` as a clone's does. A clone has a `.git`, so the item is not added and its build is the one it was.

2. **A rebuild is held on every commit.** `ArchitectureTests/ReproducibleBuildTests` copies the tree as an archive holds it, two times:
   - the files at the root that a build of `src` reads, and `src` without its `bin` and `obj`;
   - at two paths of different length and depth.

   It builds the recovery tool from each copy with `ContinuousIntegrationBuild` and locked restore. It then holds the two outputs to the same files with the same bytes, and names any file that differs. The copy carries no `.git` wherever the test runs, so it is the archive's case in every job.

3. **What a rebuild is held to.**
   - **The same platform.** A build on another operating system is a different build. The apphost is that system's, and the line endings a checkout gives the sources go into the symbols' checksums.
   - **The same SDK.** `global.json` is a floor and not a pin. A rebuild that is to match a release uses the SDK that release was built with.
   - **`ContinuousIntegrationBuild` set,** as `CI` sets it and the test passes it. Without it a build keeps its own paths, and a developer's local builds keep theirs on purpose: stack traces name files that exist.

4. **A clone and an archive are not the same build, and this record does not make them one.** A clone's build carries what source control adds:
   - the commit, in the assembly's informational version;
   - a map from `/_/` to the commit's sources on GitHub, in each symbol file.

   An archive's build carries neither. So a release that is to be rebuilt from the source it publishes is built from that source. Which of the two a release is built from is the release pipeline's decision, and there is no release pipeline yet.

## Consequences

- NFR-REL-008's build half and NFR-SUP-003's rebuild half have a test. The recovery tool is the build the test holds. The same rule maps every project's paths, since the `SourceRoot` is the tree's.
- The test costs two builds of the recovery tool's closure: about 45 seconds on a container. It sits in ArchitectureTests, which CI runs one class at a time beside the critical path.
- A new file at the root that a build reads must be added to the test's list, or the copies build without it. The test's comment says so.

## Alternatives considered

- **`PathMap` set directly.** It would map the archive's paths, but beside the map `ContinuousIntegrationBuild` already derives from `SourceRoot`, so a clone's build would carry two. One `SourceRoot` gives both shapes the one map the SDK makes.
- **The item in a clone too.** The SDK merges two source roots into one only where their paths are spelled alike, and git spells its root from the path it found the `.git` by. On Linux the two matched, and the recovery tool built from a worktree came out the same bytes with the item as without it. A path spelled another way, as Windows allows, would give a clone a second root and a second map. A clone needs nothing from the item, so the item stays out of it.
- **`ContinuousIntegrationBuild` for every Release build.** It would make a local Release build reproducible without the flag. It would also make every local stack trace name `/_/`, which helps no one debugging their own build. A release is built by CI, which sets it.
- **A CI job alone, comparing two archive builds.** It would hold the same thing, but on one platform. The traceability matrix also reads only test classes. A test runs wherever the suite runs, on all three platforms.

## What remains

- **Downloadable artifacts for every release** (NFR-REL-008's other half), and **signed ones** (NFR-SUP-003's other half). Both are the release pipeline's, and there is none.
- **The service and the command line** are built under the same rule, but no test rebuilds them. The recovery tool is what NFR-REL-008 names, and its closure is the one a clean machine needs.

  > **Built 2026-12 ([Amendment 1](#amendment-1-2026-12--every-program-under-src-is-rebuilt-in-the-source-archive-job)).** Every project under `src` is rebuilt from two copies and held to the same bytes, on Linux, in the source-archive job.

## Amendment 1 (2026-12) — every program under src is rebuilt, in the source-archive job

A release ships more than the recovery tool. It ships the service, the command line, the console's host and the snapshot helper too. Each is built under the same rule as the recovery tool, but this record held only the recovery tool's build.

**What was found.** Every project under `src` was built from each of two copies of the tree, in one build a copy. Every file each project's build wrote matched: 883 files, from all 27 projects. Nothing was changed.

**The test.** `ArchitectureTests/ReproducibleBuildTests` gains a second test.
- It copies the tree as its archive holds it, to the same two paths as the first test.
- It builds every project under `src` from each copy in one build, with `ContinuousIntegrationBuild` and locked restore. A project added later is held without being named.
- It holds every file under each project's `bin/Release` to the same bytes as the file the same project wrote in the other copy.

Every project is listed in the build, not just the programs. A build of a solution builds a project the solution does not list in that project's own default configuration. A solution of the five programs alone would build their libraries for Debug, copy them beside the programs, and compare builds that no release ships.

**What fails it.**
- `Deterministic` turned off for the service alone: the second test fails, naming the service's assembly, its symbols and its pseudo-localised resources, and the recovery tool's test passes.
- `Deterministic` turned off in Release alone for the S3 store, a library outside the recovery tool's closure: the second test fails, naming its files beside each program that carries it, and the recovery tool's test passes.

**Where it runs.** Only where `FALLBACKPLAN_REBUILD_TESTS` is 1, which the source-archive job sets; everywhere else it reports as skipped, by `ArchitectureTests/RebuildConditionAttribute`.
- Its two builds take about two minutes of every processor a runner has.
- In the build matrix those minutes would be taken from the suites the matrix waits on, and macOS's run is already the longest.
- The source-archive job runs the whole suite in about ten minutes against macOS's thirty, so it has the room. It is also the one job that builds from an archive.

The recovery tool's test still runs everywhere, so the rebuild on Windows and macOS is held for the closure a clean machine needs. The other programs' rebuild is held on Linux.

**What remains.** The release pipeline's two halves, as before.

## Status history

| Date | Status | Note |
|------|--------|------|
| 2026-12 | Accepted (built) | A build with `ContinuousIntegrationBuild` maps the tree's root to `/_/` from a `SourceRoot` in `Directory.Build.props` where no `.git` names it, so the recovery tool built from its source archive at two paths is the same bytes, as from a clone it already was; `ArchitectureTests/ReproducibleBuildTests` holds it on every platform |
| 2026-12 | Accepted (built; amended) | [Amendment 1](#amendment-1-2026-12--every-program-under-src-is-rebuilt-in-the-source-archive-job): every project under `src` is rebuilt in Release from two copies in one build a copy, and all 883 files the 27 projects wrote are held to the same bytes, in the source-archive job, where `FALLBACKPLAN_REBUILD_TESTS` is 1 |
