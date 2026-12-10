using System.Reflection;
using System.Text.RegularExpressions;
using NetArchTest.Rules;

namespace FallbackPlan.ArchitectureTests;

/// <summary>
/// NFR-PRIV-001 — "no telemetry shall leave the device without explicit
/// opt-in" — is the one requirement of its family with no falsifier. Its two
/// siblings are traced to suites; this one has been true since the product
/// was written and true only because nobody has broken it.
///
/// The claim has two halves and they are proved differently. This file is the
/// structural half: the product contains no MEANS of transmitting — no HTTP
/// client outside the one provider that speaks the S3 API to an endpoint a
/// person declared (ADR-0091), no exporter, no analytics package, and the
/// outbound-capable types confined to the six assemblies that are the peer
/// protocol, the loopback IPC and the snapshot helper's local boundary. The other half — that a default run in fact
/// transmits nothing — is observed rather than argued, in Hosts.Tests.
///
/// Neither half is sufficient alone, and saying so is the point. An
/// in-process capture sees one run of one process; a build whose package list
/// cannot grow in silence and whose libraries cannot reach the network is
/// what makes that one run worth generalising from.
///
/// Establishes NFR-PRIV-001.
/// </summary>
[TestClass]
public sealed class TelemetrySilenceTests
{
    /// <summary>
    /// The six assemblies that are allowed to reach the network, and what
    /// each of them is for. Nothing here is a telemetry path: an operator
    /// configured every one of these connections, to an endpoint they named.
    ///
    /// <list type="bullet">
    /// <item>Api — the loopback IPC. LocalServiceListener binds
    /// AddressFamily.Unix to a UnixDomainSocketEndPoint, which is a filesystem
    /// path and never an IP address; PeerCredentials reads the calling uid
    /// across it (ADR-0028), through Domain's SocketPeer, which takes the
    /// socket's handle and names no network type.</item>
    /// <item>Protocol — the peer dial (PeerTlsConnection), to an identity
    /// pinned at pairing (ADR-0030).</item>
    /// <item>Agent — the peer listener, bound only to an interface an
    /// administrator names, and SnapshotHelperClient, which dials the
    /// snapshot helper's Unix socket or named pipe on this machine; the rest
    /// of its network surface is SocketException handling.</item>
    /// <item>Cli — RemotePeer, the --connect dial.</item>
    /// <item>Web — WebConsoleHost binds Kestrel to IPAddress.Loopback
    /// (ADR-0036).</item>
    /// <item>SnapshotHelper — its own boundary: a Unix domain socket at a
    /// filesystem path, or a named pipe, both of this machine, and never an
    /// IP address (ADR-0072 Amendment 3). The agent's provider beside the
    /// probe in Filesystem.Local opens nothing; the agent dials for it, so
    /// the scanner stays off this list.</item>
    /// </list>
    ///
    /// The rule names assemblies rather than files deliberately. The
    /// outbound-capable types appear in thirteen files across the first five, most
    /// of them only catching SocketException, and a file list would need
    /// editing every time one of them gained a catch block — which is how a
    /// rule stops being read and starts being suppressed.
    /// </summary>
    private static Assembly[] NetworkOwners =>
    [
        DependencyRuleTests.Api,
        DependencyRuleTests.Protocol,
        DependencyRuleTests.Agent,
        DependencyRuleTests.Cli,
        DependencyRuleTests.Web,
        DependencyRuleTests.SnapshotHelper,
    ];

    /// <summary>
    /// The two assemblies allowed an HTTP client: the object-store providers,
    /// S3-compatible (ADR-0091) and Azure Blob (ADR-0093). Neither is a
    /// network owner — neither opens a socket of its own or names an address
    /// type — because the platform's HTTP stack does the dialling for them,
    /// to the endpoint the destination declares.
    /// </summary>
    private static Assembly[] HttpClientOwners =>
        [typeof(Storage.S3.AssemblyMarker).Assembly, typeof(Storage.AzureBlob.AssemblyMarker).Assembly];

    /// <summary>
    /// The allowance is not left standing after its reason goes. An allowlist
    /// entry for an assembly that no longer speaks HTTP is a hole waiting for
    /// the next one to, so the entry has to be earned by a reference.
    /// </summary>
    [TestMethod]
    public void Telemetry_TheHttpAllowance_IsEarnedByTheProviderThatHasIt()
    {
        foreach (var assembly in HttpClientOwners)
        {
            Assert.IsFalse(
                Types.InAssembly(assembly)
                    .ShouldNot()
                    .HaveDependencyOn("System.Net.Http")
                    .GetResult()
                    .IsSuccessful,
                $"{assembly.GetName().Name} is allowed an HTTP client and no longer uses one: take it off "
                + "the allowlist (ADR-0091, ADR-0093).");
        }
    }

    /// <summary>
    /// Every package any src project references. Twelve names, not one of
    /// which is an exporter, an HTTP library or an analytics SDK.
    ///
    /// This is pinned as a set rather than prohibited by pattern because the
    /// thing being defended against has no pattern. An update check, a crash
    /// reporter and a usage beacon do not share a name; what they share is
    /// that somebody added a dependency. So the test fails on ANY change to
    /// the list, names what appeared, and makes adding a package a decision
    /// rather than a diff nobody reads.
    /// </summary>
    private static readonly string[] PinnedPackages =
    [
        "Bodu.Collections.Concurrent",
        "Bodu.Core",
        "Bodu.Globalization.Recurrence",
        "Bodu.Security.Cryptography",
        "Bodu.Text.Encoding",
        "Microsoft.Data.Sqlite",
        "Microsoft.Extensions.Logging",
        "Microsoft.Extensions.Logging.Abstractions",
        "System.CommandLine",
        "System.Formats.Cbor",
        "System.ServiceProcess.ServiceController",
        "ZstdSharp.Port",
    ];

    /// <summary>
    /// An HTTP client is how telemetry is written. Every plausible shape of
    /// the thing this requirement forbids — an update check, a crash
    /// reporter, a usage beacon, an OTLP exporter over http/protobuf — is a
    /// request from a process to a server the operator never named, and in
    /// .NET that is System.Net.Http.
    ///
    /// The prohibition is global, including over the six assemblies that are
    /// allowed sockets, because none of them needs it and each of them is
    /// where such a call would be most natural to add: the peer protocol is
    /// raw TLS over TCP (ADR-0030), the console is served by Kestrel rather
    /// than calling out, and the IPC is a Unix domain socket. There is no
    /// legitimate HTTP client in this product, so the rule needs no allowlist
    /// — and an allowlist is what would have to be edited, visibly, if that
    /// ever stopped being true.
    ///
    /// <para>
    /// <b>Amended 2026-10 (ADR-0091).</b> It stopped being true, and this is
    /// the visible edit. An S3-compatible destination is spoken to over HTTPS,
    /// so <c>FallbackPlan.Storage.S3</c> holds an HTTP client — and it is the
    /// only assembly that does. The allowance is an allowlist of one, by
    /// assembly, for the reason the cryptography allowlist is: adding to it
    /// takes an argument. What keeps it from becoming a telemetry path is
    /// what the other rules here say about that one assembly: it reaches no
    /// socket namespace of its own, its closure is the store contract alone
    /// (<c>DependencyRuleTests</c>), only the service composes it, and every
    /// request it makes goes to the endpoint a person declared for a
    /// destination, with nothing in it but the objects that destination is
    /// owed.
    /// </para>
    /// <para>
    /// <b>Amended 2026-10 (ADR-0093).</b> The allowlist is two:
    /// <c>FallbackPlan.Storage.AzureBlob</c> speaks the Blob API over HTTPS
    /// to the account a person declared, under the same four rules.
    /// </para>
    /// </summary>
    [TestMethod]
    public void Telemetry_EverySourceAssemblyButTheObjectStoreProviders_ReachesForNoHttpClient()
    {
        foreach (var assembly in DependencyRuleTests.AllSourceAssemblies.Where(a => !HttpClientOwners.Contains(a)))
        {
            DependencyRuleTests.AssertPasses(
                Types.InAssembly(assembly)
                    .ShouldNot()
                    .HaveDependencyOnAny("System.Net.Http", "System.Net.WebClient")
                    .GetResult(),
                $"{assembly.GetName().Name} must not reference an HTTP client. " +
                "Nothing in this product speaks HTTP outbound: the peer protocol is TLS over " +
                "TCP, the console is served rather than calling out, and the service IPC is a " +
                "Unix domain socket. An HTTP client here is how telemetry, an update check or " +
                "a crash reporter would be written (NFR-PRIV-001).");
        }
    }

    /// <summary>
    /// The engine must not be able to open a socket at all. Storage,
    /// retention, replication, the catalogue, the packing layer, the
    /// diagnostics sinks — none of them has any business resolving a name or
    /// connecting to an address, and confining the capability is what makes
    /// "the default build transmits nothing" a property of the build rather
    /// than of this quarter's code review.
    ///
    /// NameResolution is in the prohibited list although nothing in the
    /// product references it today. That absence is not evidence: a hostname
    /// dial through Socket.ConnectAsync(host, port) resolves without naming
    /// System.Net.Dns in IL. The entry is there to keep the namespace absent,
    /// not to prove anything about the present.
    ///
    /// This rule does NOT forbid the peer protocol, which is the point of
    /// naming its owners. NFR-PRIV-001 has never been about connections an
    /// operator asked for; pretending the product never opens a socket would
    /// make the rule a lie that somebody would eventually have to relax.
    /// </summary>
    [TestMethod]
    public void Network_EveryAssemblyOffTheDeclaredOwners_ReachesNoNetworkNamespace()
    {
        var owners = NetworkOwners;

        foreach (var assembly in DependencyRuleTests.AllSourceAssemblies.Where(a => !owners.Contains(a)))
        {
            DependencyRuleTests.AssertPasses(
                Types.InAssembly(assembly)
                    .ShouldNot()
                    .HaveDependencyOnAny(
                        "System.Net.Sockets",
                        "System.Net.Security",
                        "System.Net.NameResolution",
                        "System.Net.Dns",
                        "System.Net.IPAddress",
                        "System.Net.IPEndPoint")
                    .GetResult(),
                $"{assembly.GetName().Name} must not reach the network. Outbound capability is " +
                "confined to Api (the loopback IPC), Protocol (the peer dial), Agent (the peer " +
                "listener), Cli (--connect), Web (Kestrel on loopback) and SnapshotHelper (its local " +
                "socket or pipe) — every one of them a connection an operator configured to an " +
                "endpoint they named, or one of this machine's. A socket anywhere " +
                "else is how the default build would stop transmitting nothing (NFR-PRIV-001).");
        }
    }

    /// <summary>
    /// The route that needs no package at all. EngineDiagnostics publishes
    /// through the in-box Meter and ActivitySource, and its own comment says
    /// exporters are a host concern — so the way telemetry leaves this
    /// product without a dependency appearing anywhere is a MeterListener or
    /// an ActivityListener attached inside it, reading those instruments and
    /// sending them on.
    ///
    /// Listening is the giveaway, not publishing: an instrument that nobody
    /// subscribes to costs a few nanoseconds and tells nobody anything, which
    /// is exactly the posture architecture 10 §5 describes. A listener is the
    /// first line of code that would change that, and it would change it
    /// without touching a project file, which is why the package pin below
    /// does not cover this case and this rule exists beside it.
    /// </summary>
    [TestMethod]
    public void InBoxTelemetry_EverySourceAssembly_AttachesNoListener()
    {
        foreach (var assembly in DependencyRuleTests.AllSourceAssemblies)
        {
            DependencyRuleTests.AssertPasses(
                Types.InAssembly(assembly)
                    .ShouldNot()
                    .HaveDependencyOnAny(
                        "System.Diagnostics.Metrics.MeterListener",
                        "System.Diagnostics.ActivityListener",
                        "System.Net.HttpListener")
                    .GetResult(),
                $"{assembly.GetName().Name} must not attach a listener to the in-box " +
                "instruments. Publishing to a Meter or an ActivitySource that nobody subscribes " +
                "to tells nobody anything; a listener is the line that turns it into telemetry, " +
                "and it needs no package reference to appear (ADR-0027 §3, ADR-0043 §1, " +
                "NFR-PRIV-001).");
        }
    }

    /// <summary>
    /// The list of things this product ships, pinned so it cannot grow in
    /// silence.
    ///
    /// It walks the project files rather than the compiled assemblies for the
    /// reason the cryptography canary already gives: a package a project
    /// references but has not called yet emits no assembly reference, so an
    /// IL-level assertion would miss exactly the commit that adds one. The
    /// project file is the containment that exists at the moment the decision
    /// is taken.
    ///
    /// The assertion is set equality in both directions. A package appearing
    /// is the case this requirement is about; a package disappearing means a
    /// containment rule elsewhere in these tests has quietly become vacuous,
    /// which is the failure the cryptography and recurrence canaries were
    /// written to catch and is worth catching here in one place for all of
    /// them.
    /// </summary>
    [TestMethod]
    public void Packages_TheSourceTree_ReferencesExactlyWhatIsPinned()
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var project in Directory.EnumerateFiles(
            Path.Combine(DependencyRuleTests.RepositoryRoot(), "src"), "*.csproj", SearchOption.AllDirectories))
        {
            foreach (Match match in Regex.Matches(
                File.ReadAllText(project), "PackageReference Include=\"([^\"]+)\""))
            {
                found.Add(match.Groups[1].Value);
            }
        }

        var appeared = found.Except(PinnedPackages, StringComparer.Ordinal).ToArray();
        var vanished = PinnedPackages.Except(found, StringComparer.Ordinal).ToArray();

        Assert.IsTrue(
            appeared.Length == 0 && vanished.Length == 0,
            "The set of packages the product ships is pinned (NFR-PRIV-001): none of them is an "
            + "exporter, an HTTP library or an analytics SDK, and that is a property of the list "
            + "rather than of any one name.\n"
            + $"Appeared: {(appeared.Length == 0 ? "(none)" : string.Join(", ", appeared))}\n"
            + $"Vanished: {(vanished.Length == 0 ? "(none)" : string.Join(", ", vanished))}\n"
            + "If a package was added deliberately, add it here and say in the commit message "
            + "what it talks to.");
    }
}
