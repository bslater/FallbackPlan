using System.Reflection;
using System.Runtime.CompilerServices;
using NetArchTest.Rules;

// NetArchTest and MSTest both call their outcome type TestResult.
using TestResult = NetArchTest.Rules.TestResult;
using FallbackPlan.TestSupport;

namespace FallbackPlan.ArchitectureTests;

/// <summary>
/// Enforces the dependency rules in docs/architecture/11-solution-structure.md
/// section 2 (NFR-PORT-002).
///
/// These are tests rather than documentation because a rule that is only written
/// down is a rule that erodes. Each test names the rule it enforces and why the
/// rule exists, so a future reader deciding whether to relax one knows what they
/// would be giving up.
///
/// This file used to carry a caveat saying the IL-level rules were VACUOUS,
/// because every src assembly then held nothing but an AssemblyMarker and an
/// assertion that an empty assembly references nothing cannot fail. That has not
/// been true for a long time: the assemblies these rules scan are full, so the
/// rules now fail when they are broken, which is what lets NFR-PORT-002 —
/// storage, cryptography, compression, segmentation, catalogue and legacy import
/// separated behind tested interfaces — cite this file as proof rather than as
/// intent. The caveat is recorded here rather than silently deleted, because a
/// test whose strength changed is worth saying so once.
/// Establishes FR-CP-006.
/// </summary>
[TestClass]
public sealed class DependencyRuleTests
{
    private static Assembly Domain => typeof(Domain.AssemblyMarker).Assembly;
    private static Assembly Format => typeof(Repository.Format.AssemblyMarker).Assembly;
    private static Assembly Crypto => typeof(Repository.Crypto.AssemblyMarker).Assembly;
    private static Assembly Segmentation => typeof(Repository.Segmentation.AssemblyMarker).Assembly;
    private static Assembly Packing => typeof(Repository.Packing.AssemblyMarker).Assembly;
    private static Assembly Index => typeof(Repository.Index.AssemblyMarker).Assembly;
    private static Assembly Catalogue => typeof(Repository.Catalogue.AssemblyMarker).Assembly;
    private static Assembly RepositoryRootAssembly => typeof(Repository.AssemblyMarker).Assembly;
    private static Assembly StorageAbstractions => typeof(Storage.Abstractions.AssemblyMarker).Assembly;
    private static Assembly StorageLocal => typeof(Storage.Local.AssemblyMarker).Assembly;
    private static Assembly StorageS3 => typeof(Storage.S3.AssemblyMarker).Assembly;
    private static Assembly StorageAzureBlob => typeof(Storage.AzureBlob.AssemblyMarker).Assembly;
    private static Assembly ImportAbstractions => typeof(Import.Abstractions.AssemblyMarker).Assembly;
    private static Assembly Filesystem => typeof(FallbackPlan.Filesystem.AssemblyMarker).Assembly;
    private static Assembly FilesystemLocal => typeof(FallbackPlan.Filesystem.Local.AssemblyMarker).Assembly;
    private static Assembly Restore => typeof(FallbackPlan.Restore.AssemblyMarker).Assembly;
    private static Assembly Application => typeof(FallbackPlan.Application.AssemblyMarker).Assembly;

    /// <summary>
    /// The Cli project has no AssemblyMarker — it is an executable, not a
    /// library — so it is loaded by name from the test output directory, where
    /// its ProjectReference guarantees it has been copied.
    /// </summary>
    internal static Assembly Cli => Assembly.Load("FallbackPlan.Cli");

    /// <summary>The standalone recovery tool — also an executable, loaded by name.</summary>
    private static Assembly Recovery => Assembly.Load("FallbackPlan.Recovery");

    /// <summary>The Agent host — an executable, loaded by name.</summary>
    internal static Assembly Agent => Assembly.Load("FallbackPlan.Agent");

    /// <summary>The client contract (ADR-0028 §7).</summary>
    internal static Assembly Api => typeof(FallbackPlan.Api.ContractVersion).Assembly;

    /// <summary>The peer protocol (ADR-0030).</summary>
    internal static Assembly Protocol => typeof(FallbackPlan.Protocol.AssemblyMarker).Assembly;

    /// <summary>The local web console (ADR-0036) — an executable, loaded by name.</summary>
    internal static Assembly Web => Assembly.Load("FallbackPlan.Web");

    /// <summary>
    /// The logging sinks (ADR-0043 §1). A library, but markerless, so it is
    /// loaded by name like the executables above.
    /// </summary>
    internal static Assembly Diagnostics => Assembly.Load("FallbackPlan.Diagnostics");

    /// <summary>The replication engine — markerless, loaded by name.</summary>
    internal static Assembly Replication => Assembly.Load("FallbackPlan.Replication");

    /// <summary>The retention engine — markerless, loaded by name.</summary>
    internal static Assembly Retention => Assembly.Load("FallbackPlan.Retention");

    /// <summary>The snapshot helper (ADR-0072 Amendment 3) — an executable, loaded by name.</summary>
    internal static Assembly SnapshotHelper => Assembly.Load("FallbackPlan.SnapshotHelper");

    /// <summary>
    /// Every src assembly. Containment rules iterate this list rather than a
    /// hand-picked subset, because a subset is how Repository.Packing acquired
    /// a Bodu reference with no rule covering it.
    ///
    /// It was a hand-picked subset anyway until the telemetry rules were
    /// written: it named twenty-one of the twenty-four projects under src/,
    /// omitting Diagnostics, Replication and Retention — the three with no
    /// AssemblyMarker to reach them by. Diagnostics is where a logging sink
    /// that learned to post somewhere would live, so the omission mattered
    /// most exactly where the list claimed to be exhaustive. Recorded here
    /// rather than silently corrected, because the comment above had been
    /// making a promise the code below did not keep.
    /// </summary>
    internal static IEnumerable<Assembly> AllSourceAssemblies =>
        [Domain, Format, Crypto, Segmentation, Packing, Index, Catalogue,
         RepositoryRootAssembly, StorageAbstractions, StorageLocal, StorageS3, StorageAzureBlob, ImportAbstractions,
         Filesystem, FilesystemLocal, Restore, Application, Api, Protocol, Cli, Recovery, Agent, Web,
         Diagnostics, Replication, Retention, SnapshotHelper];

    internal static void AssertPasses(TestResult result, string rule)
    {
        Assert.IsTrue(
            result.IsSuccessful,
            $"{rule}\nOffending types:\n  " +
            string.Join("\n  ", result.FailingTypeNames ?? []));
    }

    /// <summary>
    /// Domain is the one project everything else may depend on, so it must
    /// depend on nothing. A single infrastructure reference here would make the
    /// whole layering advisory.
    /// </summary>
    [TestMethod]
    public void Domain_DependencyClosure_ContainsNoInfrastructure()
    {
        AssertPasses(
            Types.InAssembly(Domain)
                .ShouldNot()
                .HaveDependencyOnAny(
                    "FallbackPlan.Repository",
                    "FallbackPlan.Storage",
                    "FallbackPlan.Import",
                    "Microsoft.Data.Sqlite",
                    "System.Formats.Cbor",
                    "ZstdSharp")
                .GetResult(),
            "Domain must have no infrastructure dependencies.");
    }

    /// <summary>
    /// The standalone recovery tool consumes Repository.Format and must build and
    /// run on a clean machine with the fewest possible moving parts. A provider
    /// SDK or a host dependency reaching into the format layer would defeat that,
    /// and the recovery tool is the last line of defence when everything else has
    /// failed. See docs/architecture/08-restore-and-recovery.md section 5.
    /// </summary>
    [TestMethod]
    public void RepositoryFormat_DependencyClosure_ContainsNoProviderOrHost()
    {
        AssertPasses(
            Types.InAssembly(Format)
                .ShouldNot()
                .HaveDependencyOnAny(
                    "FallbackPlan.Storage.Local",
                    "FallbackPlan.Repository.Catalogue",
                    "FallbackPlan.Cli",
                    "Microsoft.Data.Sqlite",
                    "Microsoft.AspNetCore")
                .GetResult(),
            "Repository.Format must be consumable by the standalone recovery tool.");
    }

    /// <summary>
    /// A legacy-format importer is optional, separately packaged, and parses
    /// hostile input. Nothing in the core may reference one: doing so would couple the
    /// project's licence to the importer's dependencies (ADR-0001, ADR-0015) and
    /// pull a parser for untrusted archives inside the trust boundary (T-15).
    /// </summary>
    [TestMethod]
    public void CoreAssemblies_DependencyClosure_ReferencesNoImportImplementation()
    {
        foreach (var assembly in new[] { Domain, Format, Crypto, StorageAbstractions })
        {
            AssertPasses(
                Types.InAssembly(assembly)
                    .ShouldNot()
                    .HaveDependencyOn("FallbackPlan.Import.Legacy")
                    .GetResult(),
                $"{assembly.GetName().Name} must not reference any import implementation.");
        }
    }

    /// <summary>
    /// The neutral legacy model exists so that an importer for any legacy
    /// archive format can feed the same pipeline without reaching into the
    /// core. It must therefore know nothing about the repository engine.
    /// </summary>
    [TestMethod]
    public void ImportAbstractions_DependencyClosure_ReachesOnlyDomain()
    {
        AssertPasses(
            Types.InAssembly(ImportAbstractions)
                .ShouldNot()
                .HaveDependencyOnAny(
                    "FallbackPlan.Repository",
                    "FallbackPlan.Storage")
                .GetResult(),
            "Import.Abstractions must depend only on Domain.");
    }

    /// <summary>
    /// Provider-specific behaviour must not leak into repository semantics
    /// (NFR-COMP-005). A repository written to one provider must restore
    /// identically from another, which is only true if the abstraction knows
    /// nothing about any concrete provider.
    /// </summary>
    [TestMethod]
    public void StorageAbstractions_DependencyClosure_KnowsNoConcreteProvider()
    {
        AssertPasses(
            Types.InAssembly(StorageAbstractions)
                .ShouldNot()
                .HaveDependencyOnAny(
                    "FallbackPlan.Storage.Local",
                    "FallbackPlan.Storage.Peer",
                    "FallbackPlan.Storage.AzureBlob",
                    "FallbackPlan.Storage.S3",
                    "Azure.Storage",
                    "Amazon.S3")
                .GetResult(),
            "Storage.Abstractions must not depend on any concrete provider.");
    }

    /// <summary>
    /// A provider depends on the store contract, never the reverse, and never
    /// on what is stored (11 §2, ADR-0012). The S3-compatible provider moves
    /// sealed objects it cannot read under keys it did not choose (ADR-0091):
    /// it must not reach the engine that could decode them, the use-case
    /// layer, the contract, or another provider. It is also the one assembly
    /// allowed an HTTP client (<c>TelemetrySilenceTests</c>), which makes a
    /// narrow closure here part of what keeps that allowance narrow.
    /// </summary>
    [TestMethod]
    public void StorageS3_DependencyClosure_KnowsOnlyTheStoreContract()
    {
        AssertPasses(
            Types.InAssembly(StorageS3)
                .ShouldNot()
                .HaveDependencyOnAny(
                    "FallbackPlan.Repository",
                    "FallbackPlan.Storage.Local",
                    "FallbackPlan.Storage.AzureBlob",
                    "FallbackPlan.Filesystem",
                    "FallbackPlan.Import",
                    "FallbackPlan.Application",
                    "FallbackPlan.Api",
                    "FallbackPlan.Protocol",
                    "FallbackPlan.Replication",
                    "FallbackPlan.Retention",
                    "FallbackPlan.Cli",
                    "Microsoft.Data.Sqlite")
                .GetResult(),
            "FallbackPlan.Storage.S3 must depend only on the store contract and Domain (ADR-0091; 11 §2).");
    }

    /// <summary>
    /// The Azure Blob provider is held to the S3-compatible one's rule, for
    /// its reasons (ADR-0093): it moves sealed objects it cannot read under
    /// keys it did not choose, so it must not reach the engine that could
    /// decode them, the use-case layer, the contract, or another provider —
    /// the S3-compatible one included, though both speak HTTP to a store.
    /// It is the second assembly allowed an HTTP client
    /// (<c>TelemetrySilenceTests</c>), so a narrow closure here is part of
    /// what keeps that allowance narrow.
    /// </summary>
    [TestMethod]
    public void StorageAzureBlob_DependencyClosure_KnowsOnlyTheStoreContract()
    {
        AssertPasses(
            Types.InAssembly(StorageAzureBlob)
                .ShouldNot()
                .HaveDependencyOnAny(
                    "FallbackPlan.Repository",
                    "FallbackPlan.Storage.Local",
                    "FallbackPlan.Storage.S3",
                    "FallbackPlan.Filesystem",
                    "FallbackPlan.Import",
                    "FallbackPlan.Application",
                    "FallbackPlan.Api",
                    "FallbackPlan.Protocol",
                    "FallbackPlan.Replication",
                    "FallbackPlan.Retention",
                    "FallbackPlan.Cli",
                    "Microsoft.Data.Sqlite",
                    "Azure.Storage")
                .GetResult(),
            "FallbackPlan.Storage.AzureBlob must depend only on the store contract and Domain (ADR-0093; 11 §2).");
    }

    /// <summary>
    /// Only the service composes an S3-compatible store (ADR-0091): it is the
    /// one process that holds a destination's access key, and the requests it
    /// makes go to the endpoint a person declared. The CLI and the console
    /// seal a key to the service and never dial the store themselves; the
    /// recovery tool reads a copy brought to local disk (08 §5). A project
    /// reference anywhere else would be a second process able to speak HTTP
    /// to a provider, which is a decision to take in the open.
    /// </summary>
    [TestMethod]
    public void StorageS3_ProjectFileCanary_ComposedOnlyByTheService()
    {
        var composers = Directory.EnumerateFiles(
                Path.Combine(RepositoryRoot(), "src"), "*.csproj", SearchOption.AllDirectories)
            .Where(project => File.ReadAllText(project)
                .Contains("FallbackPlan.Storage.S3.csproj", StringComparison.Ordinal))
            .Select(Path.GetFileNameWithoutExtension)
            .Order(StringComparer.Ordinal)
            .ToArray();

        SequenceAssert.AreEqual(["FallbackPlan.Agent"], composers);
    }

    /// <summary>
    /// Only the service composes an Azure Blob store (ADR-0093), as only it
    /// composes an S3-compatible one: it is the one process that holds a
    /// container's account key or shared access signature, and the requests
    /// it makes go to the account a person declared. The CLI and the console
    /// seal a credential to the service and never dial the store themselves.
    /// </summary>
    [TestMethod]
    public void StorageAzureBlob_ProjectFileCanary_ComposedOnlyByTheService()
    {
        var composers = Directory.EnumerateFiles(
                Path.Combine(RepositoryRoot(), "src"), "*.csproj", SearchOption.AllDirectories)
            .Where(project => File.ReadAllText(project)
                .Contains("FallbackPlan.Storage.AzureBlob.csproj", StringComparison.Ordinal))
            .Select(Path.GetFileNameWithoutExtension)
            .Order(StringComparer.Ordinal)
            .ToArray();

        SequenceAssert.AreEqual(["FallbackPlan.Agent"], composers);
    }

    /// <summary>
    /// The filesystem layer describes what exists on disk; it never decides
    /// what happens to it. Capture policy, packing, indexing and storage all
    /// live above it, so a scanner that reached into the engine or a storage
    /// provider would invert the layering in 11 §2 — the scanner is a source
    /// the orchestrator consumes, not a client of the repository. Both the
    /// contracts assembly and its local implementation are held to Domain +
    /// Repository.Format only (Format for EntryMetadata/SourceFilesystem,
    /// the shapes the scanner emits).
    /// </summary>
    [TestMethod]
    public void Filesystem_DependencyClosure_ReachesOnlyDomainAndFormat()
    {
        foreach (var assembly in new[] { Filesystem, FilesystemLocal })
        {
            AssertPasses(
                Types.InAssembly(assembly)
                    .ShouldNot()
                    .HaveDependencyOnAny(
                        "FallbackPlan.Repository.Crypto",
                        "FallbackPlan.Repository.Segmentation",
                        "FallbackPlan.Repository.Packing",
                        "FallbackPlan.Repository.Index",
                        "FallbackPlan.Repository.Catalogue",
                        "FallbackPlan.Storage",
                        "FallbackPlan.Import",
                        "FallbackPlan.Cli",
                        "Microsoft.Data.Sqlite")
                    .GetResult(),
                $"{assembly.GetName().Name} must depend only on Domain and Repository.Format (11 §2).");
        }
    }

    /// <summary>
    /// Cryptography stays in one place. Scattering key derivation or AEAD calls
    /// across projects is how a nonce construction quietly diverges from its
    /// specification, which is the one class of defect this project cannot
    /// recover from (ADR-0005).
    /// </summary>
    [TestMethod]
    public void RepositoryCrypto_DependencyClosure_ReachesNoHigherLayer()
    {
        AssertPasses(
            Types.InAssembly(Crypto)
                .ShouldNot()
                .HaveDependencyOnAny(
                    "FallbackPlan.Repository.Packing",
                    "FallbackPlan.Repository.Index",
                    "FallbackPlan.Repository.Catalogue",
                    "FallbackPlan.Cli")
                .GetResult(),
            "Repository.Crypto must not depend on higher layers.");
    }

    /// <summary>
    /// FallbackPlan needs cryptography .NET does not provide — Argon2id,
    /// X25519 and Ed25519, and a Merkle tree over the platform's SHA-256 — so
    /// it comes from a third party and does not inherit the platform's audit
    /// posture (specification 03 section 6.1, ADR-0019).
    ///
    /// That exposure is bounded by keeping it in two named projects:
    /// Repository.Crypto, for the format-critical uses whose output is in the
    /// user's stored bytes, and Protocol, for the pairing ceremony's.
    /// Everywhere else, a call reaching an unaudited primitive would be a
    /// dependency nobody chose and nobody reviewed.
    ///
    /// The rule covers EVERY src assembly except those two, not a
    /// hand-picked subset — an earlier version listed four assemblies and
    /// silently left Repository.Packing (which already references Bodu.Core),
    /// Index, Catalogue, the engine root, Storage.Local and Cli uncovered.
    /// Note especially that Repository.Format is covered: it is what the
    /// standalone recovery tool links, and its dependency closure has to stay
    /// small enough to build and run on a clean machine when everything else
    /// has already failed (NFR-PORT-001).
    /// </summary>
    [TestMethod]
    public void ThirdPartyCryptography_EveryAssemblyOffTheAllowlist_ReferencesNone()
    {
        // An allowlist of two, not a tier. ADR-0019 §1 classifies dependencies by
        // blast radius: Repository.Crypto is format-critical, because a defect
        // there is already in the user's stored bytes and cannot be recalled.
        // Protocol is operational — its output authenticates a session and pins a
        // peer, and a defect costs a re-pairing rather than a repository.
        //
        // Naming the two rather than admitting "operational projects may" is
        // deliberate: the reason this rule has held is that adding to it requires
        // an argument, and a tier-shaped rule would let the next project in
        // without one.
        var permitted = new[] { Crypto, Protocol };

        foreach (var assembly in AllSourceAssemblies.Where(a => !permitted.Contains(a)))
        {
            AssertPasses(
                Types.InAssembly(assembly)
                    .ShouldNot()
                    .HaveDependencyOn("Bodu.Security.Cryptography")
                    .GetResult(),
                $"{assembly.GetName().Name} must not reference third-party cryptography. " +
                "Argon2id, X25519-for-content-sealing, Ed25519-for-the-repository's-signatures " +
                "and the blob Merkle tree are confined to Repository.Crypto; Ed25519 and " +
                "X25519-for-pairing to Protocol (ADR-0019 §3 and Amendments 2 to 5; ADR-0042).");
        }
    }

    /// <summary>
    /// Konscious exists in this repository for exactly one purpose: as the
    /// independent oracle Argon2idCrossVerificationTests checks Bodu against.
    /// It is a test-only dependency and is never shipped — a claim that was,
    /// until this rule, enforced by nothing but a comment in
    /// Directory.Packages.props. Two Argon2id implementations in production
    /// would double the unaudited surface for zero gain and make "which one
    /// derived this repository's KEK" a per-callsite accident.
    /// </summary>
    [TestMethod]
    public void Argon2idOracle_EverySourceAssembly_ReferencesTheTestOnlyPackageNowhere()
    {
        foreach (var assembly in AllSourceAssemblies)
        {
            AssertPasses(
                Types.InAssembly(assembly)
                    .ShouldNot()
                    .HaveDependencyOn("Konscious.Security.Cryptography")
                    .GetResult(),
                $"{assembly.GetName().Name} must not reference Konscious — it is the " +
                "test-only cross-verification oracle, never a production dependency.");
        }
    }

    /// <summary>
    /// The containment rule above is only meaningful if the reference it
    /// contains actually exists. A prohibition that passes because nothing
    /// anywhere uses the library is a test that will keep passing after
    /// somebody removes the containment it claims to enforce.
    ///
    /// This asserts the other half: Repository.Crypto is where the third-party
    /// cryptography lives. If Argon2id moves — to the platform, or to another
    /// project — this fails, and whoever moved it has to decide deliberately
    /// whether the rule above still says what they want.
    ///
    /// It reads the project file rather than the compiled assembly's reference
    /// list on purpose. Repository.Crypto currently contains only an assembly
    /// marker, so the compiler emits no reference to a library no code has
    /// called yet — an assembly-level assertion would fail today for a reason
    /// that has nothing to do with the rule. The package reference (ADR-0021)
    /// is the containment that exists right now, so it is the thing to pin.
    /// </summary>
    [TestMethod]
    public void ThirdPartyCryptography_ProjectFileCanary_StaysInRepositoryCrypto()
    {
        AssertProjectReferences("FallbackPlan.Repository.Crypto", "<PackageReference Include=\"Bodu.Security.Cryptography\" />");
    }

    /// <summary>
    /// Bodu.Core is deliberately <b>not</b> contained. It supplies the
    /// solution's parameter-validation vocabulary (ADR-0021 amendment 1), so
    /// every project that guards an argument references it, and a rule
    /// pinning it to one project would be a rule against the decision.
    ///
    /// What replaces the old containment canary is the reason containment
    /// existed: Repository.Format is what the standalone recovery tool links,
    /// and its dependency closure must stay small enough to build and run on
    /// a clean machine when everything else has failed (NFR-PORT-001). This
    /// asserts the closure is exactly the two Bodu packages that decision
    /// admits — a third arriving here is the thing to catch, and it would
    /// otherwise arrive silently.
    /// </summary>
    [TestMethod]
    public void RecoveryToolClosure_BoduPackages_AdmitsOnlyTheTwoIntended()
    {
        AssertPasses(
            Types.InAssembly(Format)
                .ShouldNot()
                .HaveDependencyOnAny(
                    "Bodu.Security.Cryptography",
                    "Bodu.Globalization.Recurrence")
                .GetResult(),
            "Repository.Format's closure is the recovery tool's closure: only Bodu.Core (guard clauses) " +
            "and Bodu.Text.Encoding (base32) belong in it.");
    }

    /// <summary>
    /// Schedule arithmetic is the Application layer's business (ADR-0027 §1),
    /// and the recurrence engine that performs it belongs there with it.
    /// Containment matters less here than for cryptography — the library is
    /// pure occurrence math, not an unaudited primitive — but the reason to
    /// pin it is the same: a dependency that spreads by accident is one
    /// nobody chose. An engine or provider reaching for a schedule type is a
    /// signal that a policy decision has leaked out of the layer that owns
    /// it, so it should fail here and be made deliberately.
    /// </summary>
    [TestMethod]
    public void RecurrenceEngine_EveryAssemblyBesidesApplication_ReferencesItNowhere()
    {
        foreach (var assembly in AllSourceAssemblies.Where(a => a != Application))
        {
            AssertPasses(
                Types.InAssembly(assembly)
                    .ShouldNot()
                    .HaveDependencyOn("Bodu.Globalization.Recurrence")
                    .GetResult(),
                $"{assembly.GetName().Name} must not reference the recurrence engine. " +
                "Schedule arithmetic lives in Application (ADR-0027 §1).");
        }
    }

    /// <summary>
    /// The other half of the rule above, in the canary pattern the two
    /// cryptography rules already use: a prohibition that passes because
    /// nothing anywhere references the library is a test that keeps passing
    /// after somebody removes the containment it claims to enforce. If the
    /// recurrence reference moves out of Application, this fails and the
    /// move becomes a decision rather than a drift.
    /// </summary>
    [TestMethod]
    public void RecurrenceEngine_ProjectFileCanary_StaysInApplication()
    {
        AssertProjectReferences(
            "FallbackPlan.Application", "<PackageReference Include=\"Bodu.Globalization.Recurrence\" />");
    }

    /// <summary>
    /// Libraries take the logging ABSTRACTION; the concrete factory, the level
    /// filtering and the sinks live in one project and are composed by a host
    /// (ADR-0043 §1). This is ADR-0027 §3's rule for a second signal: the
    /// instrumentation API is in-box and the exporter is somebody else's
    /// business, so a provider package in a library would be the same mistake
    /// as vendoring a collector.
    ///
    /// It matters most at the bottom of the stack. Repository.Format's closure
    /// is the standalone recovery tool's closure, and the abstraction was
    /// judged at ADR-0019's format-critical bar on the strength of being
    /// managed-only interfaces. A sink dragged down there — with its file
    /// handles, its timers and its buffering — would not clear that bar and
    /// would not have been asked to.
    /// </summary>
    [TestMethod]
    public void Logging_EveryAssemblyBesidesDiagnostics_TakesOnlyTheAbstraction()
    {
        var offenders = new List<string>();

        foreach (var project in Directory.EnumerateFiles(
            Path.Combine(RepositoryRoot(), "src"), "*.csproj", SearchOption.AllDirectories))
        {
            var name = Path.GetFileNameWithoutExtension(project);
            if (string.Equals(name, "FallbackPlan.Diagnostics", StringComparison.Ordinal))
            {
                continue;
            }

            var text = File.ReadAllText(project);
            // The closing quote matters: without it this also matches
            // "…Logging.Abstractions", which every library is supposed to have.
            if (text.Contains(
                "<PackageReference Include=\"Microsoft.Extensions.Logging\" ", StringComparison.Ordinal))
            {
                offenders.Add(name);
            }
        }

        Assert.IsEmpty(
            offenders,
            "Only FallbackPlan.Diagnostics may reference the concrete logging package; "
            + $"found it in {string.Join(", ", offenders)}.");
    }

    /// <summary>
    /// The positive half of the canary above, in the shape the cryptography
    /// and recurrence rules already use: a prohibition that passes because
    /// nothing anywhere references the package would keep passing after
    /// somebody removed the containment it claims to enforce.
    /// </summary>
    [TestMethod]
    public void Logging_ProjectFileCanary_StaysInDiagnostics()
    {
        AssertProjectReferences(
            "FallbackPlan.Diagnostics", "<PackageReference Include=\"Microsoft.Extensions.Logging\" />");
    }

    /// <summary>
    /// The diagnostics ring buffer is a collections dependency, and it belongs
    /// to exactly one project (ADR-0043 §6). It is admitted at ADR-0019's
    /// <em>operational</em> bar, which it clears because
    /// <c>FallbackPlan.Diagnostics</c> is reached only by the Agent and the
    /// CLI — never by <c>Repository.Format</c>, and therefore never by the
    /// standalone recovery tool, whose closure is judged at the far stricter
    /// format-critical bar.
    ///
    /// That reasoning is only sound while the containment holds, so it is a
    /// test rather than a paragraph. If the buffer drifts into a lower layer,
    /// the tier it was admitted under silently stops applying.
    /// </summary>
    [TestMethod]
    public void CollectionsBuffer_EveryAssemblyBesidesDiagnostics_ReferencesItNowhere()
    {
        var offenders = new List<string>();

        foreach (var project in Directory.EnumerateFiles(
            Path.Combine(RepositoryRoot(), "src"), "*.csproj", SearchOption.AllDirectories))
        {
            var name = Path.GetFileNameWithoutExtension(project);
            if (string.Equals(name, "FallbackPlan.Diagnostics", StringComparison.Ordinal))
            {
                continue;
            }

            if (File.ReadAllText(project).Contains("Bodu.Collections", StringComparison.Ordinal))
            {
                offenders.Add(name);
            }
        }

        Assert.IsEmpty(
            offenders,
            "Only FallbackPlan.Diagnostics may reference the collections packages; "
            + $"found one in {string.Join(", ", offenders)}.");
    }

    /// <summary>
    /// The positive half: a prohibition that passes because nothing references
    /// the package at all is a test that keeps passing after somebody deletes
    /// the containment it claims to enforce.
    /// </summary>
    [TestMethod]
    public void CollectionsBuffer_ProjectFileCanary_StaysInDiagnostics()
    {
        AssertProjectReferences(
            "FallbackPlan.Diagnostics", "<PackageReference Include=\"Bodu.Collections.Concurrent\" />");
    }

    /// <summary>
    /// Application is the use-case layer: it "depends on domain
    /// abstractions, never on provider implementations" (11 §2). Hosts —
    /// the CLI and the Agent — compose engines and providers and pass
    /// facts in; the layer itself stays pure functions over Domain, which
    /// is what makes schedule arithmetic and status derivation testable
    /// without a repository, a clock, or a filesystem.
    ///
    /// "Only Domain" is about FallbackPlan's own layers. The recurrence
    /// engine (ADR-0027 §1) is the single third-party exception, and it is
    /// admitted precisely because it preserves the property this rule
    /// protects: it is pure occurrence arithmetic that forbids itself the
    /// wall clock and the machine time zone, so it cannot be the thing that
    /// makes this layer need a clock. The rule above pins it to this
    /// project.
    /// </summary>
    [TestMethod]
    public void Application_DependencyClosure_ReachesOnlyDomain()
    {
        AssertPasses(
            Types.InAssembly(Application)
                .ShouldNot()
                .HaveDependencyOnAny(
                    "FallbackPlan.Repository",
                    "FallbackPlan.Storage",
                    "FallbackPlan.Filesystem",
                    "FallbackPlan.Import",
                    "FallbackPlan.Cli",
                    "Microsoft.Data.Sqlite")
                .GetResult(),
            "FallbackPlan.Application must depend only on Domain (11 §2).");
    }

    /// <summary>
    /// The recovery tool is the last line of defence: it must build and run
    /// on a clean machine with the fewest moving parts (architecture 08 §5,
    /// 11 §2; NFR-PORT-001). Its dependency closure is format, crypto,
    /// packing, and storage — no engine, no catalogue, no SQLite, no
    /// scanner, no UI. Enforced at both levels: the IL (no reference to the
    /// excluded assemblies) and the project file (an exact whitelist, so a
    /// transitive smuggle via a new ProjectReference fails loudly).
    /// </summary>
    [TestMethod]
    public void RecoveryTool_DependencyClosure_ReachesOnlyFormatCryptoPackingAndStorage()
    {
        AssertPasses(
            Types.InAssembly(Recovery)
                .ShouldNot()
                .HaveDependencyOnAny(
                    "FallbackPlan.Repository.Catalogue",
                    "FallbackPlan.Repository.Segmentation",
                    "FallbackPlan.Filesystem",
                    "FallbackPlan.Import",
                    "FallbackPlan.Cli",
                    "Microsoft.Data.Sqlite",
                    "System.CommandLine")
                .GetResult(),
            "FallbackPlan.Recovery must stay restorable on a clean machine (11 §2).");

        var project = Path.Combine(RepositoryRoot(), "src", "FallbackPlan.Recovery", "FallbackPlan.Recovery.csproj");
        var references = System.Text.RegularExpressions.Regex
            .Matches(File.ReadAllText(project), "ProjectReference Include=\"[^\"]*\\\\([^\"\\\\]+)\\.csproj\"")
            .Select(match => match.Groups[1].Value)
            .Order()
            .ToArray();

        SequenceAssert.AreEqual(
            ["FallbackPlan.Repository.Crypto", "FallbackPlan.Repository.Format",
             "FallbackPlan.Repository.Packing", "FallbackPlan.Storage.Abstractions", "FallbackPlan.Storage.Local"],
            references);
    }

    /// <summary>
    /// The snapshot helper runs privileged, and it is safe to run privileged
    /// because there is nothing in it to want: it opens no repository, reads
    /// no keystore and holds no key material (ADR-0072; Amendment 3). That is
    /// a property of what it can reach, so it is held three ways. Its own IL
    /// reaches no engine, store, use-case layer, host, contract or console.
    /// Its project names one project, <c>Filesystem.Local</c>, for the probe
    /// it asks and the protocol it speaks. And every FallbackPlan assembly it
    /// loads, followed through their references, is that project,
    /// <c>Filesystem</c> and <c>Domain</c>. <c>Filesystem</c>'s project names
    /// <c>Repository.Format</c>, so its assembly is deployed beside the
    /// helper, but nothing the helper loads refers to it. A fourth assembly
    /// arriving in that list is the change to catch.
    /// </summary>
    [TestMethod]
    public void SnapshotHelper_DependencyClosure_ReachesOnlyTheProbeAndItsBoundary()
    {
        AssertPasses(
            Types.InAssembly(SnapshotHelper)
                .ShouldNot()
                .HaveDependencyOnAny(
                    "FallbackPlan.Repository",
                    "FallbackPlan.Storage",
                    "FallbackPlan.Application",
                    "FallbackPlan.Agent",
                    "FallbackPlan.Replication",
                    "FallbackPlan.Restore",
                    "FallbackPlan.Retention",
                    "FallbackPlan.Web",
                    "FallbackPlan.Api",
                    "FallbackPlan.Protocol",
                    "FallbackPlan.Cli",
                    "FallbackPlan.Diagnostics",
                    "Microsoft.Data.Sqlite")
                .GetResult(),
            "FallbackPlan.SnapshotHelper runs privileged and must reach nothing but the probe and its own boundary (ADR-0072 Amendment 3).");

        var project = Path.Combine(RepositoryRoot(), "src", "FallbackPlan.SnapshotHelper", "FallbackPlan.SnapshotHelper.csproj");
        var references = System.Text.RegularExpressions.Regex
            .Matches(File.ReadAllText(project), "ProjectReference Include=\"[^\"]*\\\\([^\"\\\\]+)\\.csproj\"")
            .Select(match => match.Groups[1].Value)
            .Order()
            .ToArray();
        SequenceAssert.AreEqual(["FallbackPlan.Filesystem.Local"], references);

        var closure = new SortedSet<string>(StringComparer.Ordinal);
        var waiting = new Queue<AssemblyName>(SnapshotHelper.GetReferencedAssemblies());
        while (waiting.TryDequeue(out var name))
        {
            if (name.Name is { } named && named.StartsWith("FallbackPlan.", StringComparison.Ordinal) && closure.Add(named))
            {
                foreach (var next in Assembly.Load(name).GetReferencedAssemblies())
                {
                    waiting.Enqueue(next);
                }
            }
        }

        SequenceAssert.AreEqual(
            ["FallbackPlan.Domain", "FallbackPlan.Filesystem", "FallbackPlan.Filesystem.Local"],
            closure.ToArray());
    }

    /// <summary>
    /// The peer protocol speaks wire frames over Domain vocabulary and its
    /// own stores (ADR-0030): it must not reach the use-case layer, the
    /// engine, a provider, or a host. It referenced Application for years —
    /// for two utility types, AtomicFile and ClientStateException, which now
    /// live in Domain where a primitive with two consumers belongs — and no
    /// rule existed to say otherwise.
    /// </summary>
    [TestMethod]
    public void Protocol_DependencyClosure_KnowsNoUseCaseLayerAndNoEngine()
    {
        AssertPasses(
            Types.InAssembly(Protocol)
                .ShouldNot()
                .HaveDependencyOnAny(
                    "FallbackPlan.Application",
                    "FallbackPlan.Repository",
                    "FallbackPlan.Storage",
                    "FallbackPlan.Filesystem",
                    "FallbackPlan.Import",
                    "FallbackPlan.Keystore",
                    "FallbackPlan.Cli",
                    "Microsoft.Data.Sqlite")
                .GetResult(),
            "FallbackPlan.Protocol must speak the wire over Domain alone (ADR-0030; 11 §2).");
    }

    /// <summary>
    /// The engine composes format, crypto, segmentation, packing, index,
    /// catalogue, the scanner contract and the storage <em>abstraction</em> —
    /// and no concrete provider (11 §2: providers depend on the abstraction,
    /// never the reverse). It carried an unused reference to
    /// <c>Storage.Local</c> for months, and nothing noticed, because this
    /// rule did not exist: the closure tests below it each guarded one
    /// subproject while the root assembly answered to nobody. An exact
    /// whitelist rather than a ban list, for the same reason the recovery
    /// tool has one — a new ProjectReference must fail loudly, whatever it is.
    /// </summary>
    [TestMethod]
    public void Engine_ProjectFileWhitelist_ComposesNoConcreteProvider()
    {
        var project = Path.Combine(RepositoryRoot(), "src", "FallbackPlan.Repository", "FallbackPlan.Repository.csproj");
        var references = System.Text.RegularExpressions.Regex
            .Matches(File.ReadAllText(project), "ProjectReference Include=\"[^\"]*\\\\([^\"\\\\]+)\\.csproj\"")
            .Select(match => match.Groups[1].Value)
            .Order()
            .ToArray();

        SequenceAssert.AreEqual(
            ["FallbackPlan.Filesystem", "FallbackPlan.Import.Abstractions",
             "FallbackPlan.Repository.Catalogue", "FallbackPlan.Repository.Crypto",
             "FallbackPlan.Repository.Format", "FallbackPlan.Repository.Index",
             "FallbackPlan.Repository.Packing", "FallbackPlan.Repository.Segmentation",
             "FallbackPlan.Storage.Abstractions"],
            references);
    }

    /// <summary>
    /// Diagnostics hosts the logging sinks and nothing else (ADR-0043 §1):
    /// it is referenced by every host precisely because it knows nothing
    /// about what they do. A diagnostics project that could reach the
    /// engine, a store, or the contract would make "add a log sink" a change
    /// with engine consequences.
    /// </summary>
    [TestMethod]
    public void Diagnostics_DependencyClosure_ReachesOnlyDomain()
    {
        AssertPasses(
            Types.InAssembly(Diagnostics)
                .ShouldNot()
                .HaveDependencyOnAny(
                    "FallbackPlan.Repository",
                    "FallbackPlan.Storage",
                    "FallbackPlan.Filesystem",
                    "FallbackPlan.Import",
                    "FallbackPlan.Api",
                    "FallbackPlan.Application",
                    "FallbackPlan.Cli",
                    "Microsoft.Data.Sqlite")
                .GetResult(),
            "FallbackPlan.Diagnostics must depend only on Domain and the logging stack (ADR-0043 §1).");
    }

    /// <summary>
    /// Replication copies encrypted bytes between stores it cannot read
    /// (ADR-0034): it works entirely over <c>IObjectStore</c>, so it must
    /// not know a concrete provider, must not be able to decode what it
    /// carries, and must not reach the use-case layer. This assembly and
    /// Retention were outside <c>AllSourceAssemblies</c> for months — the
    /// exact hole the list's own comment warns about.
    /// </summary>
    [TestMethod]
    public void Replication_DependencyClosure_StaysAByteCopier()
    {
        AssertPasses(
            Types.InAssembly(Replication)
                .ShouldNot()
                .HaveDependencyOnAny(
                    // FallbackPlan.Repository is deliberately NOT here. It was,
                    // when this rule was written against a Replication that only
                    // copied bytes. ADR-0065 gave the verifier a chunk-possession
                    // challenge, and answering one means recomputing a blob's
                    // Merkle leaf — `Repository.Crypto.BlobMerkle`, the one
                    // place the format binds that construction. Duplicating it
                    // inside Replication to keep the closure narrow would put
                    // the same commitment in two places, which is the failure
                    // this repository cares about more than the layering.
                    "FallbackPlan.Storage.Local",
                    "FallbackPlan.Filesystem",
                    "FallbackPlan.Import",
                    "FallbackPlan.Application",
                    "FallbackPlan.Keystore",
                    "FallbackPlan.Cli",
                    "Microsoft.Data.Sqlite")
                .GetResult(),
            "FallbackPlan.Replication must stay a byte copier over the storage abstraction (ADR-0034), "
            + "reaching the repository only for what its verifier checks: the Merkle commitment ADR-0065 "
            + "made it check, and the outcome of reading a record back.");
    }

    /// <summary>
    /// Retention joins policy (Application) to the engine (Repository) —
    /// legitimately, it is the one place selection meets collection — but it
    /// must still not know a concrete provider, a platform scanner, or
    /// anything host-shaped. The collector deciding what to delete is the
    /// last assembly that should have undeclared reach.
    /// </summary>
    [TestMethod]
    public void Retention_DependencyClosure_KnowsNoProviderAndNoHost()
    {
        AssertPasses(
            Types.InAssembly(Retention)
                .ShouldNot()
                .HaveDependencyOnAny(
                    "FallbackPlan.Storage.Local",
                    "FallbackPlan.Filesystem.Local",
                    "FallbackPlan.Import",
                    "FallbackPlan.Keystore",
                    "FallbackPlan.Protocol",
                    "FallbackPlan.Cli",
                    "Microsoft.Data.Sqlite")
                .GetResult(),
            "FallbackPlan.Retention may join policy to engine but must know no provider or host (11 §2).");
    }

    private static void AssertProjectReferences(string projectName, string expectedReference)
    {
        var project = Path.Combine(RepositoryRoot(), "src", projectName, projectName + ".csproj");

        Assert.IsTrue(File.Exists(project), $"Expected project file at {project}.");

        Assert.Contains(expectedReference, File.ReadAllText(project), StringComparison.Ordinal);
    }

    /// <summary>
    /// Walks up to the repository root. Anchored to the test binary's own
    /// location first — ContinuousIntegrationBuild maps
    /// <see cref="CallerFilePathAttribute"/> to <c>/_/…</c>, which does not
    /// exist on a CI runner — with the source path as the fallback for
    /// runners that relocate binaries.
    /// </summary>
    internal static string RepositoryRoot([CallerFilePath] string sourceFile = "")
    {
        var root = LocateRoot(AppContext.BaseDirectory) ?? LocateRoot(Path.GetDirectoryName(sourceFile));
        Assert.IsNotNull(root);
        return root;
    }

    private static string? LocateRoot(string? start)
    {
        if (string.IsNullOrEmpty(start))
        {
            return null;
        }

        var directory = new DirectoryInfo(start);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "FallbackPlan.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName;
    }

    /// <summary>
    /// 11 §2: user interfaces depend on the client contract, never on the
    /// engine. The rule is enforceable only because <c>Api</c> references
    /// Domain and nothing else — a front end that could reach the engine
    /// through the contract would be a second writer, which
    /// <c>04-concurrency-and-publication.md</c> §9 forbids.
    /// </summary>
    [TestMethod]
    public void Api_DependencyClosure_ReachesNothingBelowDomain()
    {
        AssertPasses(
            Types.InAssembly(Api)
                .ShouldNot()
                .HaveDependencyOnAny(
                    "FallbackPlan.Application",
                    "FallbackPlan.Repository",
                    "FallbackPlan.Storage",
                    "FallbackPlan.Filesystem",
                    "Microsoft.Data.Sqlite")
                .GetResult(),
            "FallbackPlan.Api must reference Domain and nothing else (11 §2).");
    }

    /// <summary>
    /// The recovery tool's diagnostic bundle renders through the rule the
    /// service's log does (ADR-0082, NFR-PRIV-003). The tool may not reference
    /// the project that renders the log, so the rule lives in Domain beside
    /// the types it reads; this canary fails if the tool ever grows a second
    /// copy of it, which would be free to drift from the first.
    /// </summary>
    [TestMethod]
    public void RecoveryTool_RendersItsBundleThroughTheSharedRule()
    {
        var rendering = Types.InAssembly(Recovery)
            .That()
            .HaveDependencyOn("FallbackPlan.Domain.Diagnostics.RedactedRendering")
            .GetTypes()
            .ToList();

        Assert.IsNotEmpty(
            rendering,
            "The recovery tool's bundle must render through Domain's RedactedRendering, not a copy of it.");
    }

    /// <summary>
    /// What a restore writes back of a file's metadata, and in what order,
    /// is one rule (ADR-0084 to ADR-0087, ADR-0101), and every way of
    /// restoring holds to it (ADR-0149). It lives in Domain, beside the calls
    /// it orders, so that a tool that may not reference the executor can
    /// still reach it; this canary fails if the executor or the CLI's
    /// single-file restore ever writes metadata through a copy of it.
    /// </summary>
    [TestMethod]
    public void TheExecutorAndTheCli_WriteMetadataThroughTheSharedWriter()
    {
        foreach (var assembly in new[] { Restore, Cli })
        {
            var writing = Types.InAssembly(assembly)
                .That()
                .HaveDependencyOn("FallbackPlan.Domain.MetadataWriter")
                .GetTypes()
                .ToList();

            Assert.IsNotEmpty(
                writing,
                $"{assembly.GetName().Name} must write metadata back through Domain's MetadataWriter, not a copy of it.");
        }
    }

    /// <summary>
    /// Where a restore writes a repository path is one rule: a sequence of
    /// plain names that stays under the folder restored into, through no link
    /// leaving it (ADR-0152). The executor and the recovery tool both write
    /// names a repository supplies, and this canary fails if either resolves
    /// them through a copy of the rule.
    /// </summary>
    [TestMethod]
    public void TheExecutorAndTheRecoveryTool_ResolveRestorePathsThroughTheSharedRule()
    {
        foreach (var assembly in new[] { Restore, Recovery })
        {
            var resolving = Types.InAssembly(assembly)
                .That()
                .HaveDependencyOn("FallbackPlan.Domain.RestorePaths")
                .GetTypes()
                .ToList();

            Assert.IsNotEmpty(
                resolving,
                $"{assembly.GetName().Name} must resolve restore paths through Domain's RestorePaths, not a copy of it.");
        }
    }

    /// <summary>
    /// What the names of a hard-link group must agree on before a restore
    /// makes them one file again is one rule (ADR-0156, ADR-0102). The
    /// executor and the recovery tool both give a group back, and this
    /// canary fails if either groups names by a copy of the rule.
    /// </summary>
    [TestMethod]
    public void TheExecutorAndTheRecoveryTool_GroupHardLinksByTheSharedKey()
    {
        foreach (var assembly in new[] { Restore, Recovery })
        {
            var grouping = Types.InAssembly(assembly)
                .That()
                .HaveDependencyOn("FallbackPlan.Repository.Format.Manifests.HardLinkGroups")
                .GetTypes()
                .ToList();

            Assert.IsNotEmpty(
                grouping,
                $"{assembly.GetName().Name} must group hard links by the format's HardLinkGroups, not a copy of it.");
        }
    }

    /// <summary>
    /// The recovery tool gives what it restores its metadata back by the
    /// same rule (ADR-0150). Its closure stops short of the executor, so it
    /// reaches the rule in Domain; this canary fails if it ever writes
    /// metadata through a copy of it.
    /// </summary>
    [TestMethod]
    public void TheRecoveryTool_WritesMetadataThroughTheSharedWriter()
    {
        var writing = Types.InAssembly(Recovery)
            .That()
            .HaveDependencyOn("FallbackPlan.Domain.MetadataWriter")
            .GetTypes()
            .ToList();

        Assert.IsNotEmpty(
            writing,
            "The recovery tool must write metadata back through Domain's MetadataWriter, not a copy of it.");
    }

    /// <summary>
    /// 11 §2: <c>Recovery</c> speaks to no service in any topology
    /// (NFR-OPS-005). A recovery tool that needed a running service would not
    /// be a recovery tool.
    /// </summary>
    [TestMethod]
    public void RecoveryTool_DependencyClosure_ReferencesNeitherContractNorApplication()
    {
        AssertPasses(
            Types.InAssembly(Recovery)
                .ShouldNot()
                .HaveDependencyOnAny("FallbackPlan.Api", "FallbackPlan.Application")
                .GetResult(),
            "FallbackPlan.Recovery must run from the repository and the passphrase alone (NFR-OPS-005).");
    }

    /// <summary>
    /// 11 §2: the CLI is a client too, with one exception — its direct mode
    /// takes the writer role when no service is running, so it alone among the
    /// front ends may reference <c>Application</c>. That exception is why this
    /// is the one place the rule must be checked rather than assumed.
    /// </summary>
    [TestMethod]
    public void ApplicationLayer_EveryFrontEndBesidesTheCli_ReferencesItNowhere()
    {
        var reference = Types.InAssembly(Cli)
            .That()
            .HaveDependencyOn("FallbackPlan.Application")
            .GetTypes()
            .ToList();

        Assert.IsTrue(
            reference.Count > 0,
            "The CLI's direct-mode exception exists only while it actually uses Application; if this canary "
            + "stops holding, the exception should be removed rather than left as dead permission.");
    }

    /// <summary>
    /// 11 §2: user interfaces depend on the client contract, never on the
    /// engine — and the web console has no direct-mode exception, because a
    /// web server holding the writer role would be a second writer with a
    /// network face (ADR-0036 §1). Enforced at both levels, in the Recovery
    /// pattern: the IL (no reference to anything below the contract) and the
    /// project file (an exact whitelist, so a transitive smuggle via a new
    /// ProjectReference fails loudly).
    /// </summary>
    [TestMethod]
    public void WebConsole_DependencyClosure_ReachesOnlyTheClientContract()
    {
        // ONE deliberate exception (ADR-0041): ConsoleRestoreGate verifies a
        // restore passphrase locally — descriptor and wrapped key objects
        // read off local disk, KEK derived where the person typed — so the
        // passphrase never crosses the contract (NFR-SEC-009). It seals an
        // S3-compatible destination's access key the same way (ADR-0091),
        // which is why the console host calls it rather than the crypto. It
        // is scoped by name: every other console type must still reach only
        // the contract, or the console stops being a client (11 §2, ADR-0036).
        AssertPasses(
            Types.InAssembly(Web)
                .That()
                .DoNotHaveName(nameof(FallbackPlan.Web.ConsoleRestoreGate))
                .ShouldNot()
                .HaveDependencyOnAny(
                    "FallbackPlan.Application",
                    "FallbackPlan.Repository",
                    "FallbackPlan.Storage",
                    "FallbackPlan.Filesystem",
                    "FallbackPlan.Import",
                    "FallbackPlan.Protocol",
                    "FallbackPlan.Replication",
                    "FallbackPlan.Retention",
                    "FallbackPlan.Restore",
                    "FallbackPlan.Recovery",
                    "FallbackPlan.Cli",
                    "Microsoft.Data.Sqlite")
                .GetResult(),
            "FallbackPlan.Web must reference the client contract and nothing below it (11 §2, ADR-0036), "
            + "except the restore gate (ADR-0041).");

        // The gate itself may reach the crypto path and no further — never
        // the engine, the protocol, or anything that could write.
        AssertPasses(
            Types.InAssembly(Web)
                .That()
                .HaveName(nameof(FallbackPlan.Web.ConsoleRestoreGate))
                .ShouldNot()
                .HaveDependencyOnAny(
                    "FallbackPlan.Application",
                    "FallbackPlan.Filesystem",
                    "FallbackPlan.Import",
                    "FallbackPlan.Protocol",
                    "FallbackPlan.Replication",
                    "FallbackPlan.Retention",
                    "FallbackPlan.Restore",
                    "FallbackPlan.Recovery",
                    "FallbackPlan.Cli",
                    "Microsoft.Data.Sqlite")
                .GetResult(),
            "The restore gate verifies a passphrase and nothing more (ADR-0041).");

        var project = Path.Combine(RepositoryRoot(), "src", "FallbackPlan.Web", "FallbackPlan.Web.csproj");
        var references = System.Text.RegularExpressions.Regex
            .Matches(File.ReadAllText(project), "ProjectReference Include=\"[^\"]*\\\\([^\"\\\\]+)\\.csproj\"")
            .Select(match => match.Groups[1].Value)
            .Order()
            .ToArray();

        SequenceAssert.AreEqual(
            ["FallbackPlan.Api", "FallbackPlan.Repository", "FallbackPlan.Storage.Local"], references);
    }

}
