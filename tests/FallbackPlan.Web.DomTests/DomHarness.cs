using System.Runtime.CompilerServices;
using System.Threading.Channels;
using FallbackPlan.Api;
using FallbackPlan.Api.Transport;
using FallbackPlan.TestSupport;
using FallbackPlan.Web;
using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

// The fake client and the console harness here are deliberate copies of
// their Web.Tests counterparts. This repository has no InternalsVisibleTo
// anywhere and that absence is a recorded position; the duplication is the
// price of that rule and is meant to be visible — the same trade
// ConsoleLogging documents between the Web and Recovery hosts. If the copies
// drift, they drift because the suites' needs drifted, which is information.

/// <summary>
/// A service client that does nothing but answer, so the browser suite tests
/// the page for what it is: markup, gating, and behaviour against a console
/// whose service always answers as told.
/// </summary>
internal sealed class FakeServiceClient : IFallbackPlanClient
{
    private readonly Channel<JobProgressEvent> _progress = Channel.CreateUnbounded<JobProgressEvent>();

    private readonly List<ServiceCommand> _received = [];

    private long _sequence;

    /// <summary>
    /// The commands the console has sent, in order, as a copy taken under the
    /// lock each is recorded under. The page keeps polling while a test reads
    /// this, so the list itself is never handed out to be enumerated.
    /// </summary>
    public IReadOnlyList<ServiceCommand> Received
    {
        get
        {
            lock (_received)
            {
                return [.. _received];
            }
        }
    }

    public Func<ServiceCommand, ServiceResult> Respond { get; set; } = _ => new AcknowledgedResult();

    public ContractVersion ServiceContractVersion => ContractVersion.Current;

    public ValueTask<ServiceResult> ExecuteAsync(ServiceCommand command, CancellationToken cancellationToken)
    {
        lock (_received)
        {
            _received.Add(command);
        }

        return ValueTask.FromResult(Respond(command));
    }

    public async IAsyncEnumerable<JobProgressEvent> WatchAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var progress in _progress.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return progress;
        }
    }

    public void Emit(FallbackPlan.Domain.Jobs.JobProgress progress) =>
        _progress.Writer.TryWrite(new JobProgressEvent(Interlocked.Increment(ref _sequence), progress));

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>The factory the console is started against.</summary>
internal sealed class FakeClientFactory : IServiceClientFactory
{
    public FakeServiceClient Client { get; } = new();

    /// <summary>When set, every connect fails the way an absent service does.</summary>
    public bool Unreachable { get; set; }

    public string Address => "(fake state directory)";

    public ValueTask<IFallbackPlanClient> ConnectAsync(CancellationToken cancellationToken) =>
        Unreachable
            ? throw new ServiceConnectionException("No service is listening at '(fake state directory)'.")
            : ValueTask.FromResult<IFallbackPlanClient>(Client);
}

/// <summary>
/// One running console on an ephemeral loopback port against the fake client,
/// plus the tokened URL a browser opens it with.
/// </summary>
internal sealed class DomHarness : IAsyncDisposable
{
    private readonly string _state;

    private DomHarness(string state, RunningConsole console, ConsoleAuth auth, FakeClientFactory clients)
    {
        _state = state;
        Console = console;
        Auth = auth;
        Clients = clients;
    }

    public RunningConsole Console { get; }

    public ConsoleAuth Auth { get; }

    public FakeClientFactory Clients { get; }

    /// <summary>The page URL carrying this run's token, as the terminal would print it.</summary>
    public string TokenedUrl => $"{Console.BaseAddress}?token={Auth.Token}";

    public static async Task<DomHarness> StartAsync()
    {
        var state = Path.Combine(Path.GetTempPath(), "fbp-dom", Guid.NewGuid().ToString("n")[..12]);
        Directory.CreateDirectory(state);

        var auth = ConsoleAuth.CreateWithRandomToken();
        var clients = new FakeClientFactory();
        var console = await WebConsoleHost.StartAsync(
            new WebConsoleOptions { StateDirectory = state, Port = 0 }, clients, auth);

        return new DomHarness(state, console, auth, clients);
    }

    /// <summary>
    /// Waits for a command matching <paramref name="matches"/> to arrive at
    /// the fake — the page's actions round-trip through real HTTP, so a
    /// click's command lands a beat after the click returns.
    /// </summary>
    public async Task<TCommand> ReceivedAsync<TCommand>(
        Func<TCommand, bool>? matches = null, int timeoutMilliseconds = 30_000)
        where TCommand : ServiceCommand
    {
        var deadline = Environment.TickCount64 + timeoutMilliseconds;
        while (Environment.TickCount64 < deadline)
        {
            var found = Clients.Client.Received.OfType<TCommand>()
                .FirstOrDefault(command => matches is null || matches(command));
            if (found is not null)
            {
                return found;
            }

            await Task.Delay(50);
        }

        throw new AssertFailedException(
            $"No {typeof(TCommand).Name} arrived at the fake within {timeoutMilliseconds} ms.");
    }

    public async ValueTask DisposeAsync()
    {
        await Console.DisposeAsync();
        try
        {
            Directory.Delete(_state, recursive: true);
        }
        catch (IOException)
        {
            // A straggling handle on a temp directory is not a test failure.
        }
    }
}

/// <summary>
/// The uncaught errors a page raises, recorded from the moment it is built.
/// </summary>
/// <remarks>
/// The console's actions are async functions the click router never awaits,
/// so one that throws after an await rejects a promise nobody holds. Nothing
/// reaches the screen: the control it disabled stays disabled, the step it
/// was on stays up, and the only evidence is a line in devtools. That is how
/// the first-account step stranded people. A test waiting on an outcome
/// therefore fails with the page's own error the moment there is one, rather
/// than with a timeout that says only what did not appear.
/// </remarks>
internal sealed class PageErrors
{
    private readonly List<string> _seen = [];

    private readonly TaskCompletionSource<string> _first = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public PageErrors(IPage page) =>
        page.PageError += (_, error) =>
        {
            lock (_seen)
            {
                _seen.Add(error);
            }

            _first.TrySetResult(error);
        };

    /// <summary>
    /// Awaits <paramref name="outcome"/>, failing at once if the page throws
    /// before it arrives, and then asserts the page threw nothing at all.
    /// </summary>
    public async Task UntilAsync(Task outcome)
    {
        if (await Task.WhenAny(outcome, _first.Task) == _first.Task)
        {
            Assert.Fail("The page threw before the outcome arrived: " + await _first.Task);
        }

        await outcome;
        lock (_seen)
        {
            Assert.IsEmpty(_seen, "The page threw: " + string.Join(" | ", _seen));
        }
    }
}

/// <summary>
/// The wire shapes the suites keep reaching for — one place to mint a
/// describe answer and the common descriptors, so a test's fake reads as
/// its scenario rather than as constructor plumbing.
/// </summary>
internal static class Wire
{
    /// <summary>The set identity the suites use throughout.</summary>
    public static readonly string SetId = new('a', 32);

    /// <summary>A device identity for describes.</summary>
    public const string DeviceIdHex = "00112233445566778899aabbccddeeff";

    /// <summary>The passphrase the installation the suites describe was set up with.</summary>
    public const string Passphrase = "the right passphrase!!";

    /// <summary>
    /// The service's grant-recipient scalar: the suites' describe answers
    /// publish its public half, and a test opens the grants the page sends
    /// with it.
    /// </summary>
    public static readonly byte[] RecipientScalar = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);

    /// <summary>
    /// The facts a set-up installation publishes for deriving under its
    /// passphrase (contract 1.28): the salt, the cost, and the sealing key the
    /// derivation must reproduce. The cost is the least Argon2id takes, which
    /// an opening derivation accepts as a stored fact, so the suites stay quick.
    /// </summary>
    public static readonly (string Salt, uint MemoryKib, uint Iterations, byte Parallelism, string SealingPublicKey) Facts =
        DeriveFacts();

    private static (string, uint, uint, byte, string) DeriveFacts()
    {
        var parameters = new FallbackPlan.Domain.Configuration.Argon2Parameters { MemoryKiB = 64, Iterations = 1, Parallelism = 1 };
        var salt = Enumerable.Repeat((byte)0x5A, FallbackPlan.Repository.Crypto.KekDerivation.SaltLength).ToArray();
        using var passphrase = FallbackPlan.Repository.Crypto.Passphrase.Create(Passphrase);
        using var authority = FallbackPlan.Repository.Crypto.WriteOnlyDerivation.Derive(
            passphrase, parameters, salt, FallbackPlan.Domain.Configuration.KdfValidationMode.OpenRepository);
        return (System.Convert.ToHexStringLower(salt), parameters.MemoryKiB, parameters.Iterations, parameters.Parallelism,
            System.Convert.ToHexStringLower(authority.Credential.SealingPublicKey));
    }

    /// <summary>The contract this build's service answers at, from which it answers a browser in the language its page is given (ADR-0238).</summary>
    public static readonly string Contract = ContractVersion.Current.ToString();

    public static ServiceDescriptionResult Describe(
        string setupState, string? signedInUser = null, string? archivesRoot = "/archives") =>
        new(
            "1.18", "test", "vm", "/state", false, 0,
            ArchivesRoot: archivesRoot,
            RestoreGrantRecipient: System.Convert.ToHexStringLower(
                FallbackPlan.Repository.Crypto.ContentSealing.PublicKeyOf(RecipientScalar)),
            SetupState: setupState,
            DeviceId: DeviceIdHex,
            SignedInUser: signedInUser,
            KdfSalt: Facts.Salt,
            KdfMemoryKib: Facts.MemoryKib,
            KdfIterations: Facts.Iterations,
            KdfParallelism: Facts.Parallelism,
            SealingPublicKey: Facts.SealingPublicKey);

    /// <summary>Whether <paramref name="envelopeHex"/> is a grant of the suites' installation, sealed to its recipient.</summary>
    public static bool IsTheInstallationsGrant(string? envelopeHex)
    {
        if (envelopeHex is null)
        {
            return false;
        }

        var scalar = FallbackPlan.Repository.Crypto.WriteOnlyProvisioning.OpenGrant(
            RecipientScalar, System.Convert.FromHexString(envelopeHex));
        try
        {
            return System.Convert.ToHexStringLower(FallbackPlan.Repository.Crypto.ContentSealing.PublicKeyOf(scalar))
                == Facts.SealingPublicKey;
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(scalar);
        }
    }

    public static BackupSetDescriptor Set(string name = "docs", string? id = null) =>
        new(id ?? SetId, name, "/src", null, [], [], ["vault"]);

    public static SnapshotDescriptor Snapshot(
        ulong capturedAt, string id = "snap-1", long? observedClockSkewMs = null, string? setId = null,
        string? implausibleCaptureTime = null) =>
        new(id, setId ?? SetId, capturedAt, CaptureStatus: 1, Files: 3, ConsistencyMethod: 1,
            ObservedClockSkewMs: observedClockSkewMs, ImplausibleCaptureTime: implausibleCaptureTime);
}

/// <summary>
/// One headless Chromium for the whole assembly. Launched only where the run
/// opted in (<see cref="BrowserConditionAttribute.Variable"/>) — assembly
/// initialisation runs even when every test is condition-skipped, and a
/// launch attempt on a machine with no browser would turn those skips into
/// errors.
/// </summary>
[TestClass]
public sealed class BrowserSession
{
    private static IPlaywright? _playwright;

    /// <summary>The shared browser; null when the run did not opt in.</summary>
    public static IBrowser? Browser { get; private set; }

    /// <summary>A new isolated context accepting downloads.</summary>
    public static Task<IBrowserContext> NewContextAsync() =>
        Browser!.NewContextAsync(new BrowserNewContextOptions { AcceptDownloads = true });

    /// <summary>A new isolated context whose browser asks for pages in <paramref name="locale"/>.</summary>
    public static Task<IBrowserContext> NewContextAsync(string locale) =>
        Browser!.NewContextAsync(new BrowserNewContextOptions { AcceptDownloads = true, Locale = locale });

    /// <summary>A new isolated context whose system prefers <paramref name="colorScheme"/>.</summary>
    public static Task<IBrowserContext> NewContextAsync(ColorScheme colorScheme) =>
        Browser!.NewContextAsync(new BrowserNewContextOptions { AcceptDownloads = true, ColorScheme = colorScheme });

    /// <summary>A new isolated context whose window is <paramref name="width"/> by <paramref name="height"/> CSS pixels.</summary>
    public static Task<IBrowserContext> NewContextAsync(int width, int height) =>
        Browser!.NewContextAsync(new BrowserNewContextOptions { AcceptDownloads = true, ViewportSize = new() { Width = width, Height = height } });

    [AssemblyInitialize]
    public static async Task StartAsync(TestContext context)
    {
        _ = context;
        if (Environment.GetEnvironmentVariable(BrowserConditionAttribute.Variable) != "1")
        {
            return;
        }

        _playwright = await Microsoft.Playwright.Playwright.CreateAsync();
        Browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });

        // The ceremony's finish runs a real Argon2 derivation in the console;
        // the library's five-second default assertion window is tuned for
        // pages that only shuffle DOM, not for one that does key derivation.
        Assertions.SetDefaultExpectTimeout(30_000);
    }

    [AssemblyCleanup]
    public static async Task StopAsync()
    {
        if (Browser is not null)
        {
            await Browser.DisposeAsync();
        }

        _playwright?.Dispose();
    }
}
