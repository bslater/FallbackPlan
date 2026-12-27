using Bodu;
using System.CommandLine;
using System.Globalization;
using System.Security.Cryptography;
using FallbackPlan.Api;
using FallbackPlan.Api.Transport;
using FallbackPlan.Application;
using FallbackPlan.Cli;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Domain.Status;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Catalogue;
using FallbackPlan.Repository.Catalogue.Forensic;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Index.Journal;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Protocol;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Cli.Resources;
using RestoreResult = FallbackPlan.Repository.RestoreResult;
using FallbackPlan.Diagnostics;
using Microsoft.Extensions.Logging;

namespace FallbackPlan.Cli;

/// <summary>
/// The CLI's commands, built as a callable unit rather than as top-level
/// statements. Everything here used to live in <c>Main</c>, where it could
/// only be reached by launching a process — which is why the whole surface
/// measured zero coverage: not because the commands were untested by
/// oversight, but because nothing could call them.
/// </summary>
/// <remarks>
/// <see cref="RunAsync"/> takes the argument list and an optional
/// <see cref="InvocationConfiguration"/>, so a test drives a real command
/// end to end — parsing, engine work, exit code — in process.
/// </remarks>
public static class CliApplication
{
    /// <summary>
    /// The seam is <see cref="FallbackPlan.Filesystem.IFileSystemSource.DeviceOf"/>
    /// being an interface member — a test double answers it like any other
    /// filesystem question. The field's own type is concrete because a
    /// private field assigned exactly one implementation gains nothing from
    /// interface typing (CA1859).
    /// </summary>
    private static readonly FallbackPlan.Filesystem.Local.LocalFileSystemSource DeviceProbe = new();

    /// <summary>Parses <paramref name="args"/> and runs the matching command.</summary>
    /// <param name="args">The command line, as the process received it.</param>
    /// <param name="configuration">Where output and errors are written; defaults to the console.</param>
    /// <returns>The process exit code: 0 on success.</returns>
    public static async Task<int> RunAsync(string[] args, InvocationConfiguration? configuration = null)
    {
        ThrowHelper.ThrowIfNull(args);

        // Writers, not Console: tests capture output by passing them in,
        // rather than by mutating global console state — which would make
        // the CLI tests unsafe to run in parallel with anything else.
        var output = configuration?.Output ?? Console.Out;
        var error = configuration?.Error ?? Console.Error;
        // The low-level phase-0 CLI (wave F5): init, archive, inspect-blob,
        // inspect-manifest, rebuild-index, verify, restore-file. Deliberately thin —
        // every command is a straight line into the engine with no logic of its own,
        // so what it demonstrates is the engine, not the shell around it.

        // --repo and --passphrase-env are required for a verb that works the
        // local repository, but a verb reaching a remote service over --connect
        // has neither (the service holds the repository). Requiredness is
        // therefore conditional and enforced in the handler — see Repo/
        // PassphraseEnv below and ResolveRemote — rather than by the parser,
        // which can only say "always" or "never".
        var repoOption = new Option<string?>("--repo")
        {
            Description = "Path of the repository store root. Required for direct mode — working on a repository in this process. Omit it to ask the running service instead, which is what --set alone does.",
        };
        var passphraseEnvOption = new Option<string?>("--passphrase-env")
        {
            Description = "Name of the environment variable holding the passphrase (never the passphrase itself). Required unless --connect names a remote service.",
        };
        var stateOption = new Option<string?>("--state")
        {
            Description = "Client-local state directory (writer identity, sequence, catalogue, spool). Defaults per repository under the user profile; required with --connect (it holds this console's peer identity and pairings).",
        };
        var directOption = new Option<bool>("--direct")
        {
            Description = "Do the work in this process even if a service is running. Refused if the service holds the writer role.",
        };
        var connectOption = new Option<string?>("--connect")
        {
            Description = "Reach a remote paired service at host:port over the peer protocol instead of the local repository (ADR-0028 §5). Requires --state and --fingerprint.",
        };
        var fingerprintOption = new Option<string?>("--fingerprint")
        {
            Description = "Fingerprint of the pinned service to expect when using --connect (the key it was paired to must answer).",
        };
        var logLevelOption = new Option<string?>("--log-level")
        {
            Description =
                "How much to log to standard error: trace, debug, information, warning, error, critical or none. "
                + "Reads FALLBACKPLAN_LOG_LEVEL when absent; warnings and above otherwise.",
            Recursive = true,
        };

        // The level is read straight from the arguments rather than from the
        // parse result: every handler below closes over the composition, so it
        // has to exist before the commands that use it are built. The option is
        // still declared — recursively, on the root — so the parser accepts it
        // wherever it is written and `--help` describes it.
        string? LogLevelArgument()
        {
            for (var i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "--log-level")
                {
                    return args[i + 1];
                }
            }

            return null;
        }

        if (!LoggingOptions.TryResolveLevel(
                LogLevelArgument(),
                Environment.GetEnvironmentVariable(LoggingOptions.LevelVariable),
                configured: null,
                out var logLevel,
                out var levelRefusal,
                fallback: LogLevel.Warning))
        {
            error.WriteLine(Strings.FormatCliApplication_ErrorLine(levelRefusal));
            return 1;
        }

        // The console's own output is its result, not its log, so nothing
        // below Warning reaches standard error unless somebody asked for it —
        // and no file sink at all, because `<state>/logs` belongs to the
        // service that owns the state directory, not to a command passing
        // through it (ADR-0043 §6).
        using var logging = LoggingComposition.Create(
            new LoggingOptions { Default = logLevel, Directory = null, Console = true },
            error);
        var sessionLogger = logging.Factory.CreateLogger<CliSession>();
        var catalogueLogger = logging.Factory.CreateLogger<Catalogue>();

        var root = new RootCommand(
            "FallbackPlan — encrypted backup: repository tooling, backup and restore, and the console for a running service");
        root.Options.Add(logLevelOption);

        Command WithSession(Command command)
        {
            command.Options.Add(repoOption);
            command.Options.Add(passphraseEnvOption);
            command.Options.Add(stateOption);
            root.Subcommands.Add(command);
            return command;
        }

        // A verb that can also reach a remote service: everything WithSession
        // gives, plus the two options that name one. The repo/passphrase it
        // inherits are only needed on the local path, so they stay optional and
        // are validated there.
        Command WithRemoteCapableSession(Command command)
        {
            WithSession(command);
            command.Options.Add(connectOption);
            command.Options.Add(fingerprintOption);
            return command;
        }

        // Requiredness the parser cannot express: needed on the local path,
        // absent on the remote one.
        string Repo(ParseResult parse) => parse.GetValue(repoOption) is { Length: > 0 } value
            ? value
            : throw new CliFailureException(Strings.CliApplication_RepoRequired);
        string PassphraseEnv(ParseResult parse) => parse.GetValue(passphraseEnvOption) is { Length: > 0 } value
            ? value
            : throw new CliFailureException(Strings.CliApplication_PassphraseEnvRequired);

        // Resolves the remote target when --connect is given, or null for the
        // local path. Refuses the combinations that cannot mean anything: mixing
        // --connect with --direct (both claim to decide where the work runs), or
        // omitting the --state and --fingerprint --connect depends on. A verb
        // whose --state is its own option names it.
        (string Host, int Port, string State, string Fingerprint)? ResolveRemote(
            ParseResult parse, bool direct, Option<string?>? state = null)
        {
            if (parse.GetValue(connectOption) is not { } connect)
            {
                return null;
            }

            if (direct)
            {
                throw new CliFailureException(
                    Strings.CliApplication_ConnectWithDirect);
            }

            if (!TryParseEndpoint(connect, out var host, out var port))
            {
                throw new CliFailureException(Strings.FormatCliApplication_NotHostPort(connect));
            }

            var consoleState = parse.GetValue(state ?? stateOption)
                ?? throw new CliFailureException(
                    Strings.CliApplication_ConnectRequiresState);
            var fingerprint = parse.GetValue(fingerprintOption)
                ?? throw new CliFailureException(
                    Strings.CliApplication_ConnectRequiresFingerprint);

            return (host, port, consoleState, fingerprint);
        }

        // A query verb over the remote binding: dial the pinned service, send one
        // command, and insist on the result it should answer with. The read verbs
        // that go through the gateway do not need this — the gateway carries them
        // — but snapshots, ls and status read the catalogue directly on the local
        // path, so the remote path is theirs to drive.
        async Task<TResult> QueryRemoteAsync<TResult>(
            (string Host, int Port, string State, string Fingerprint) target,
            ServiceCommand command,
            CancellationToken cancellationToken)
            where TResult : ServiceResult
        {
            await using var connection = await RemotePeer.ConnectAsync(
                target.Host, target.Port, target.State, target.Fingerprint, "fallbackplan-cli", cancellationToken)
                .ConfigureAwait(false);

            var result = await connection.Client.ExecuteAsync(command, cancellationToken).ConfigureAwait(false);
            return result switch
            {
                TResult expected => expected,
                ServiceError error => throw new CliFailureException(error.Message),
                _ => throw new CliFailureException(Strings.FormatCliApplication_ServiceAnswered(result.GetType().Name)),
            };
        }

        // The same one-command query against the LOCAL service, for the verbs
        // whose local path otherwise reads the catalogue directly: with no
        // --repo they are service-only, against the shared default
        // installation when --state is absent too (FR-SVC-016) — the same
        // connection the web console makes, no repository and no passphrase
        // involved.
        async Task<TResult> QueryLocalServiceAsync<TResult>(
            string? stateDirectory, ServiceCommand command, CancellationToken cancellationToken)
            where TResult : ServiceResult
        {
            var state = stateDirectory is { Length: > 0 } ? stateDirectory : InstallationDefaults.StateDirectory;

            LocalServiceClient client;
            try
            {
                client = await LocalServiceClient.ConnectAsync(state, "fallbackplan-cli", cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (ServiceConnectionException)
            {
                throw new CliFailureException(
                    Strings.FormatCliApplication_NoServiceListeningStart(state));
            }

            await using (client.ConfigureAwait(false))
            {
                await new SessionCache(state).PresentAsync(client, cancellationToken).ConfigureAwait(false);
                error.WriteLine(Strings.FormatCliApplication_ModeServiceAnswered(state));

                var result = await client.ExecuteAsync(command, cancellationToken).ConfigureAwait(false);
                return result switch
                {
                    // The refusal first: a caller content with any answer
                    // asks for ServiceResult, which a refusal also is.
                    ServiceError serviceError => throw new CliFailureException(serviceError.Message),
                    TResult expected => expected,
                    _ => throw new CliFailureException(
                        Strings.FormatCliApplication_ServiceAnswered(result.GetType().Name)),
                };
            }
        }

        // Several commands over one connection to the service, local or
        // remote, for the verbs that unlock a restore source with the
        // passphrase before they may name a backup's files (FR-WOR-007): the
        // source serves the session that opened it, which every connection
        // here presents alike.
        async Task<TResult> WithServiceAsync<TResult>(
            ParseResult parse,
            Func<IFallbackPlanClient, Task<TResult>> work,
            CancellationToken cancellationToken,
            Option<string?>? consoleState = null)
        {
            if (ResolveRemote(parse, direct: false, consoleState) is { } target)
            {
                error.WriteLine(Strings.FormatOperationGateway_ModeRemote(target.Host, target.Port));
                await using var connection = await RemotePeer.ConnectAsync(
                    target.Host, target.Port, target.State, target.Fingerprint, "fallbackplan-cli", cancellationToken)
                    .ConfigureAwait(false);
                return await work(connection.Client).ConfigureAwait(false);
            }

            var state = parse.GetValue(stateOption) is { Length: > 0 } named ? named : InstallationDefaults.StateDirectory;
            LocalServiceClient client;
            try
            {
                client = await LocalServiceClient.ConnectAsync(state, "fallbackplan-cli", cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (ServiceConnectionException)
            {
                throw new CliFailureException(
                    Strings.FormatCliApplication_NoServiceListeningStart(state));
            }

            await using (client.ConfigureAwait(false))
            {
                await new SessionCache(state).PresentAsync(client, cancellationToken).ConfigureAwait(false);
                error.WriteLine(Strings.FormatCliApplication_ModeServiceAnswered(state));
                return await work(client).ConfigureAwait(false);
            }
        }

        ValueTask<CliSession> OpenSessionAsync(ParseResult parse, CancellationToken cancellationToken) => CliSession.OpenAsync(
            Repo(parse), PassphraseEnv(parse), parse.GetValue(stateOption), cancellationToken, sessionLogger);

        // An engineering verb — one the service contract carries no command for
        // — takes the device's writer role for its duration and says so. Direct
        // mode is never a fallback that happens silently (ADR-0028 §3): "did my
        // backup run against the same state the service uses" is a question an
        // operator must not have to guess at, and if a service holds the role
        // this refuses naming the holder rather than proceeding anyway.
        async ValueTask<CliSession> OpenWritingSessionAsync(
            ParseResult parse, string verb, CancellationToken cancellationToken)
        {
            var session = await CliSession.OpenAsync(
                Repo(parse),
                PassphraseEnv(parse),
                parse.GetValue(stateOption),
                writerRole: true,
                cancellationToken,
                sessionLogger).ConfigureAwait(false);

            error.WriteLine(Strings.FormatCliApplication_ModeDirectNoEquivalent(verb, session.StateDirectory));
            return session;
        }

        // A read verb goes to the service when one is listening and reads the
        // repository itself when none is. Unlike a write, neither path takes the
        // writer role, so this is never refused for holding it — the choice is
        // about who does the reading, not about who is allowed to. A command
        // that named NO repository is service-only, against the shared default
        // installation when --state is absent too (FR-SVC-016) — the same
        // connection the web console makes, no passphrase involved.
        async Task<int> ReadThroughGatewayAsync(
            ParseResult parse,
            Func<IOperationGateway, CancellationToken, ValueTask<OperationReport>> operation,
            CancellationToken cancellationToken)
        {
            var remote = ResolveRemote(parse, parse.GetValue(directOption));
            var gateway = remote is { } target
                ? await OperationGateway.OpenForRemoteAsync(
                    target.Host, target.Port, target.State, target.Fingerprint, cancellationToken,
                    parse.GetValue(passphraseEnvOption)).ConfigureAwait(false)
                : parse.GetValue(repoOption) is not { Length: > 0 } && !parse.GetValue(directOption)
                ? await OperationGateway.OpenServiceOnlyAsync(
                    parse.GetValue(stateOption), cancellationToken, parse.GetValue(passphraseEnvOption)).ConfigureAwait(false)
                : await OperationGateway.OpenForReadAsync(
                    Repo(parse),
                    PassphraseEnv(parse),
                    parse.GetValue(stateOption),
                    parse.GetValue(directOption),
                    cancellationToken,
                    sessionLogger).ConfigureAwait(false);

            await using (gateway.ConfigureAwait(false))
            {
                error.WriteLine(gateway.Mode);

                var report = await operation(gateway, cancellationToken).ConfigureAwait(false);
                foreach (var line in report.Lines)
                {
                    output.WriteLine(line);
                }

                return report.Ok ? 0 : 2;
            }
        }

        async Task<int> GuardAsync(Func<Task<int>> action)
        {
            try
            {
                return await action().ConfigureAwait(false);
            }
            catch (CliFailureException exception)
            {
                error.WriteLine(Strings.FormatCliApplication_ErrorLine(exception.Message));
                return 1;
            }
            catch (ClientStateException exception)
            {
                error.WriteLine(Strings.FormatCliApplication_ErrorLine(exception.Message));
                return 1;
            }
            catch (NewerFormatException exception)
            {
                // A write into a repository a newer build upgraded: the
                // operator's to resolve with that build, never a bug.
                error.WriteLine(Strings.FormatCliApplication_ErrorLine(exception.Message));
                return 1;
            }
            catch (FormatException exception)
            {
                error.WriteLine(Strings.FormatCliApplication_ErrorLine(exception.Message));
                return 1;
            }
            catch (IOException exception)
            {
                error.WriteLine(Strings.FormatCliApplication_ErrorLine(exception.Message));
                return 1;
            }
            catch (UnauthorizedAccessException exception)
            {
                // The platform's refusal, a flag's or a folder's permissions,
                // is the operator's to resolve, as an I/O fault is (ADR-0180
                // Amendment 9).
                error.WriteLine(Strings.FormatCliApplication_ErrorLine(exception.Message));
                return 1;
            }
        }

        static string Hex(ReadOnlyMemory<byte> bytes) => Convert.ToHexString(bytes.Span).ToLowerInvariant();

        // Removes a spool that did not become its file, and says what the
        // platform said where its folder will not let it go: null when it is
        // gone (ADR-0180 Amendment 9).
        static string? Unspool(string spool)
        {
            try
            {
                if (File.Exists(spool))
                {
                    File.Delete(spool);
                }

                return null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return exception.Message;
            }
        }

        // Which pinned peer to expect. A claimant that has just paired knows
        // the fingerprint, but asking for it is friction at the worst moment —
        // so a single peer pinned to store for this machine is taken as the
        // answer, and anything else is named rather than guessed at.
        static Protocol.PeerIdentity ResolveClaimPeer(PeerGrantStore grants, string? fingerprint)
        {
            if (fingerprint is { Length: > 0 })
            {
                return grants.Grants
                    .FirstOrDefault(grant => string.Equals(
                        grant.Identity.Fingerprint, fingerprint, StringComparison.OrdinalIgnoreCase))
                    ?.Identity
                    ?? throw new CliFailureException(
                        Strings.FormatCliApplication_NoPeerFingerprintPinned(fingerprint));
            }

            var candidates = grants.Grants
                .Where(grant => grant.Role is PeerRole.StoresForUs or PeerRole.Both)
                .ToList();

            return candidates.Count switch
            {
                1 => candidates[0].Identity,
                0 => throw new CliFailureException(
                    Strings.CliApplication_NoPeerPinnedStore),
                _ => throw new CliFailureException(
                    Strings.FormatCliApplication_PeersPinnedStoreMachine(candidates.Count)),
            };
        }
        static bool TryParseEndpoint(string target, out string host, out int port)
        {
            host = string.Empty;
            port = 0;
            var colon = target.LastIndexOf(':');
            if (colon <= 0 || colon == target.Length - 1)
            {
                return false;
            }

            host = target[..colon];
            return int.TryParse(target[(colon + 1)..], CultureInfo.InvariantCulture, out port) && port is > 0 and <= 65535;
        }

        static ObjectId ParseObjectId(string hex)
        {
            try
            {
                return ObjectId.FromBytes(Convert.FromHexString(hex));
            }
            catch (Exception exception) when (exception is FormatException or ArgumentException)
            {
                throw new CliFailureException(Strings.FormatCliApplication_NotHexDigitObjectIdentifier(hex));
            }
        }

        // ---------------------------------------------------------------- init

        {
            var createdByOption = new Option<string>("--created-by")
            {
                Description = "Informational creator string recorded in the descriptor.",
                DefaultValueFactory = _ => "fallbackplan-cli/0.1",
            };
            var formatVersionOption = new Option<int>("--format-version")
            {
                Description = "The on-disk format to create, fixed for the repository's life. "
                    + $"{FormatLimits.FormatVersion} is the default, which seals a data blob's record keys under one "
                    + "key agreement, each record's wrapping key derived with its object (ADR-0235); "
                    + $"{FormatVersions.AccountNames} makes a key agreement for every record, and its folders name the "
                    + "accounts their files' access lists name by number, so a restore on another machine can find "
                    + "them there (ADR-0234); "
                    + $"{FormatVersions.PaddedRecords} names none, and pads every record's stored length to a Padme "
                    + "length (ADR-0224); "
                    + $"{FormatVersions.UnstatedRecordLengths} does not pad, and its records' headers state no plaintext "
                    + "length (ADR-0223); "
                    + $"{FormatVersions.ReferenceRuns} states it, and is the first format a file "
                    + "too large for one manifest can be backed up in, its references in reference runs (ADR-0202); "
                    + $"{FormatVersions.StandInFailures}'s capture "
                    + "failures may say what stands in their place (ADR-0197); "
                    + $"{FormatVersions.FileFlagsAndLinkForms} keeps a file's flags and a link's "
                    + $"form without them (ADR-0184); {FormatVersions.RelocatableRecords} writes relocatable records "
                    + "without an index generation (ADR-0052).",
                DefaultValueFactory = _ => FormatLimits.FormatVersion,
            };
            var acknowledgeLossOption = new Option<bool>("--acknowledge-loss")
            {
                Description = "Acknowledge that a repository's passphrase can never change and that losing it "
                    + "loses the backup irrecoverably (ADR-0042).",
            };
            var command = new Command(
                "init",
                "Create a new repository at --repo: every key derives from the passphrase, nothing is stored, "
                + "content seals to a public key (ADR-0042). Requires --acknowledge-loss.");
            command.Options.Add(repoOption);
            command.Options.Add(passphraseEnvOption);
            command.Options.Add(createdByOption);
            command.Options.Add(acknowledgeLossOption);
            command.Options.Add(formatVersionOption);
            root.Subcommands.Add(command);

            command.SetAction((parse, cancellationToken) => GuardAsync(async () =>
            {
                var store = StoreComposition.OpenLocal(Repo(parse));
                using var passphrase = CliSession.ReadPassphrase(PassphraseEnv(parse));
                    var requested = parse.GetValue(formatVersionOption);
                var settings = RepositoryCreationSettings.Default with
                {
                    CreatedBy = parse.GetValue(createdByOption)!,
                    FormatVersion = requested is >= 0 and <= ushort.MaxValue ? (ushort)requested : (ushort)0,
                };

                // Validated here rather than left to the lifecycle, which
                // refuses an unwritable version with an ArgumentException
                // GuardAsync does not catch — the difference between
                // "error: …" and a stack trace. Nothing is written either way.
                var validation = settings.Validate();
                if (!validation.IsValid)
                {
                    throw new CliFailureException(
                        Strings.FormatCliApplication_CreationSettingsInvalid(
                            string.Join(", ", validation.Defects.Select(defect => defect.Message))));
                }

                // The loss acknowledgement is the ceremony, not a speed bump
                // (ADR-0042 §11, architecture 03 §1 rule 6): there is no
                // recovery path to offer later, so consent is collected
                // before the descriptor exists. `init` is the one creation
                // path with no wizard in front of it, which is why it asks.
                if (!parse.GetValue(acknowledgeLossOption))
                {
                    throw new CliFailureException(
                        Strings.CliApplication_PassphraseNeverChanges);
                }

                var (created, authority) = await RepositoryLifecycle.CreateFromPassphraseAsync(
                    store, passphrase, settings, (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    cancellationToken).ConfigureAwait(false);
                using (created)
                using (authority)
                {
                    output.WriteLine(Strings.FormatCliApplication_CreatedRepository(Base32.Encode(created.RepositoryId.ToArray())));
                    output.WriteLine(Strings.CliApplication_PassphraseOnlyKey);
                }

                output.WriteLine(Strings.CliApplication_FormatUnstable);
                return 0;
            }));
        }

        // ------------------------------------------------------------- archive

        {
            var fileArgument = new Argument<string>("file") { Description = "Path of the file to archive." };
            var cdcOption = new Option<bool>("--cdc") { Description = "Segment with cdc-v1 (default parameters) instead of fixed-v1." };
            var command = WithSession(new Command("archive", "Publish one file as a snapshot through the full 08 §10 order."));
            command.Arguments.Add(fileArgument);
            command.Options.Add(cdcOption);

            command.SetAction((parse, cancellationToken) => GuardAsync(async () =>
            {
                var filePath = parse.GetValue(fileArgument)!;
                if (!File.Exists(filePath))
                {
                    throw new CliFailureException(Strings.FormatCliApplication_DoesNotExist(filePath));
                }

                using var session = await OpenWritingSessionAsync(parse, "archive", cancellationToken).ConfigureAwait(false);
                var policy = parse.GetValue(cdcOption)
                    ? CapturePolicy.Default with
                    {
                        SegmentationProfile = FallbackPlan.Domain.Profiles.SegmentationProfile.CdcV1,
                        CdcParameters = CdcParameters.Default,
                    }
                    : CapturePolicy.Default;

                var orchestrator = new PublicationOrchestrator(
                    policy,
                    session.Repository.RepositoryId,
                    session.Writer,
                    session.CurrentGeneration,
                    session.Repository.Keys,
                    session.Repository.Credential,
                    session.Store,
                    session.CreateSequence(),
                    session.SpoolDirectory,
                    session.Repository.EffectiveFormatVersion);

                var snapshotId = RandomNumberGenerator.GetBytes(16);
                var fileName = Path.GetFileName(filePath);

                PublishedSnapshot published;
                var source = File.OpenRead(filePath);
                await using (source.ConfigureAwait(false))
                {
                    published = await orchestrator.PublishAsync(
                        new BackupJob(
                            source,
                            System.Text.Encoding.UTF8.GetBytes(fileName),
                            session.DeviceId,
                            session.BackupSetId,
                            snapshotId,
                            (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                            DeclaredMaxDurationMs: 3_600_000,
                            ExpiryGeneration: session.CurrentGeneration.Value + 2,
                            ClientVersion: "fallbackplan-cli/0.1"),
                        cancellationToken).ConfigureAwait(false);
                }

                RecordDumps.WriteArchived(output, snapshotId, published);
                return 0;
            }));
        }

        // -------------------------------------------------------- inspect-blob

        {
            var keyArgument = new Argument<string>("store-key") { Description = "Store key of the blob, e.g. blobs/data/ab/…" };
            var command = WithSession(new Command("inspect-blob", "Open one blob's envelope and authenticated record table."));
            command.Arguments.Add(keyArgument);

            command.SetAction((parse, cancellationToken) => GuardAsync(async () =>
            {
                using var session = await OpenSessionAsync(parse, cancellationToken).ConfigureAwait(false);
                var key = ObjectKey.Parse(parse.GetValue(keyArgument)!);

                var metadata = await session.Store.GetMetadataAsync(key, cancellationToken).ConfigureAwait(false);
                if (!metadata.Found)
                {
                    throw new CliFailureException(Strings.FormatCliApplication_NoObjectExists(key.Value));
                }

                using var deriver = new FallbackPlan.Repository.Crypto.ObjectIdDeriver(session.Repository.Credential.ContentIdKey.ToArray());
                using var reader = await BlobReader.OpenAsync(
                    session.Store, key, metadata.Metadata!.Length, session.Repository.RepositoryId,
                    session.Repository.Keys.DeriveClassKey, deriver, cancellationToken).ConfigureAwait(false);

                RecordDumps.WriteBlob(output, reader, metadata.Metadata.Length);

                return 0;
            }));
        }

        // ---------------------------------------------------- inspect-manifest

        {
            var idArgument = new Argument<string>("object-id") { Description = "Hex object identifier of the manifest record." };
            var command = WithSession(new Command("inspect-manifest", "Decode one manifest record and print its logical content."));
            command.Arguments.Add(idArgument);

            command.SetAction((parse, cancellationToken) => GuardAsync(async () =>
            {
                using var session = await OpenSessionAsync(parse, cancellationToken).ConfigureAwait(false);
                var objectId = ParseObjectId(parse.GetValue(idArgument)!);

                using var reader = new RepositoryReader(session.Repository.RepositoryId, session.Repository.Keys, session.Store, session.ReadAuthority);
                await reader.LoadBlobsAsync(cancellationToken).ConfigureAwait(false);

                if (!reader.TryLocateRecord(objectId, out _, out var entry))
                {
                    throw new CliFailureException(Strings.CliApplication_NoRecordWithObjectIdentifier);
                }

                var read = await reader.ReadSegmentAsync(objectId, cancellationToken).ConfigureAwait(false);
                if (read.Outcome != RecordReadOutcome.Ok)
                {
                    throw new CliFailureException(Strings.FormatCliApplication_RecordFailedRead(read.Outcome));
                }

                RecordDumps.WriteManifest(output, entry, read);

                return 0;
            }));
        }

        // ------------------------------------------------------- rebuild-index

        {
            var forensicOption = new Option<bool>("--forensic")
            {
                Description = "Rebuild from blob recovery footers instead of the index plane (07 §10).",
            };
            var targetSnapshotOption = new Option<string?>("--target-snapshot")
            {
                Description = "Forensic only: stop as soon as this snapshot id (hex) and its dependencies are located.",
            };
            var targetPathOption = new Option<string?>("--target-path")
            {
                Description = "Forensic only: within --target-snapshot, a file or folder (separated by /), so that only the folders leading to it are read.",
            };
            var catalogueOption = new Option<string?>("--catalogue")
            {
                Description = "Catalogue database path. Defaults to the state directory's per-archive catalogue.",
            };
            var command = WithSession(new Command("rebuild-index", "Rebuild the local catalogue from the store."));
            command.Options.Add(forensicOption);
            command.Options.Add(targetSnapshotOption);
            command.Options.Add(targetPathOption);
            command.Options.Add(catalogueOption);

            command.SetAction((parse, cancellationToken) => GuardAsync(async () =>
            {
                if (parse.GetValue(targetPathOption) is not null && parse.GetValue(targetSnapshotOption) is null)
                {
                    throw new CliFailureException(Strings.CliApplication_TargetPathRequiresTargetSnapshot);
                }

                using var session = await OpenWritingSessionAsync(parse, "rebuild-index", cancellationToken).ConfigureAwait(false);
                var cataloguePath = parse.GetValue(catalogueOption) ?? session.CataloguePath;
                using var catalogue = Catalogue.Open(cataloguePath, session.Repository.RepositoryId, catalogueLogger);

                IReadOnlyList<DamageFinding> findings;
                long findingsRecorded;
                var targetFound = true;
                if (parse.GetValue(forensicOption))
                {
                    ForensicTarget target = (parse.GetValue(targetSnapshotOption), parse.GetValue(targetPathOption)) switch
                    {
                        ({ } snapshotHex, { } targetPath) => new ForensicTarget.SnapshotPath(Convert.FromHexString(snapshotHex), targetPath),
                        ({ } snapshotHex, null) => new ForensicTarget.Snapshot(Convert.FromHexString(snapshotHex)),
                        _ => new ForensicTarget.Everything(),
                    };

                    using var rebuilder = new ForensicRebuilder(
                        session.Store, session.Repository.RepositoryId, session.Repository.Credential);
                    var report = await rebuilder.RebuildAsync(catalogue, target, cancellationToken).ConfigureAwait(false);

                    if (report.Resumed)
                    {
                        output.WriteLine(Strings.CliApplication_ForensicResumed);
                    }

                    var records = OperationGateway.Count(report.RecordsIndexed);
                    var metadataBlobs = OperationGateway.Count(report.MetadataBlobsScanned);
                    var dataBlobs = OperationGateway.Count(report.DataBlobsScanned);
                    output.WriteLine(report.TargetSatisfied
                        ? Strings.FormatCliApplication_ForensicRebuilt(records, metadataBlobs, dataBlobs)
                        : Strings.FormatCliApplication_ForensicRebuiltUnsatisfied(records, metadataBlobs, dataBlobs));
                    findings = report.Findings;
                    findingsRecorded = report.FindingsRecorded;
                    targetFound = report.TargetFound;
                }
                else
                {
                    if (parse.GetValue(targetSnapshotOption) is not null)
                    {
                        throw new CliFailureException(Strings.CliApplication_TargetSnapshotRequiresForensicCheckpoint);
                    }

                    var loader = new IndexLoader(
                        session.Store, session.Repository.RepositoryId, session.Repository.Credential,
                        logging.Factory.CreateLogger<IndexLoader>());

                    // Precedence rule 3 (specification 07 §3) needs to know
                    // which blobs the store still holds, and this is the only
                    // place that knows. Without it the rebuild assumes every
                    // blob is live and serves locations into blobs collection
                    // removed — the index naming an object no blob holds.
                    using var inventory = new RepositoryReader(
                        session.Repository.RepositoryId, session.Repository.Keys, session.Store, session.ReadAuthority);
                    await inventory.LoadBlobsAsync(cancellationToken).ConfigureAwait(false);

                    var accounting = await SequenceAccounting.LoadAsync(
                        session.Store, session.Repository.RepositoryId, session.Repository.Credential,
                        session.CurrentGeneration.Value, cancellationToken).ConfigureAwait(false);

                    var report = await new CatalogueRebuilder(
                        loader, logging.Factory.CreateLogger<CatalogueRebuilder>()).RebuildAsync(
                        catalogue,
                        session.CurrentGeneration.Value,
                        IndexLoader.GapPatienceGenerations,
                        isSequenceAccountedAsync: accounting.IsAccountedAsync,
                        cancellationToken,
                        CatalogueRebuilder.KnownBlobs(
                            inventory.Blobs.Select(blob => blob.BlobId),
                            inventoryComplete: inventory.SkippedBlobs.Count == 0)).ConfigureAwait(false);

                    output.WriteLine(Strings.FormatCliApplication_RebuildApplied(
                        OperationGateway.Count(report.DeltasApplied),
                        OperationGateway.Count(report.CheckpointsApplied),
                        OperationGateway.Count(report.LocationsRecorded)));
                    findings = report.Findings;
                    findingsRecorded = findings.Count;
                }

                foreach (var finding in findings)
                {
                    output.WriteLine(Strings.FormatCliApplication_RebuildFinding(DamageWords(finding.Kind), finding.Detail));
                }

                if (findingsRecorded > findings.Count)
                {
                    output.WriteLine(Strings.FormatCliApplication_FindingsShown(
                        OperationGateway.Count(findings.Count), OperationGateway.Count(findingsRecorded)));
                }

                output.WriteLine(Strings.FormatCliApplication_CataloguePath(cataloguePath));
                if (!targetFound)
                {
                    error.WriteLine(Strings.CliApplication_ForensicTargetNotFound);
                    return 1;
                }

                return findingsRecorded == 0 ? 0 : 2;
            }));
        }

        // -------------------------------------------------------------- verify

        {
            var levelOption = new Option<string>("--level")
            {
                Description = "Blob verification level: locator | digest | records (05 §8).",
                DefaultValueFactory = _ => "digest",
            };
            var fileOption = new Option<string?>("--file")
            {
                Description = "Verify one file version (hex manifest object id) end to end instead of blobs.",
            };
            var command = WithRemoteCapableSession(new Command("verify", "Verify blobs at a chosen level, or one file version end to end."));
            command.Options.Add(levelOption);
            command.Options.Add(fileOption);
            command.Options.Add(directOption);

            command.SetAction((parse, cancellationToken) => GuardAsync(async () =>
            {
                // --file has no service equivalent: the contract's verify takes a
                // level and sweeps the store, with no way to name one manifest.
                // So this branch stays direct and says so rather than pretending
                // the flag routes.
                if (parse.GetValue(fileOption) is { } manifestIdHex)
                {
                    using var session = await OpenSessionAsync(parse, cancellationToken).ConfigureAwait(false);
                    error.WriteLine(Strings.CliApplication_ModeDirectVerifyFile);

                    using var reader = new RepositoryReader(session.Repository.RepositoryId, session.Repository.Keys, session.Store, session.ReadAuthority);
                    await reader.LoadBlobsAsync(cancellationToken).ConfigureAwait(false);

                    var read = await reader.ReadSegmentAsync(ParseObjectId(manifestIdHex), cancellationToken).ConfigureAwait(false);
                    if (read.Outcome != RecordReadOutcome.Ok)
                    {
                        throw new CliFailureException(Strings.FormatCliApplication_ManifestRecordFailedRead(read.Outcome));
                    }

                    using var engine = new VerifyEngine(session.Repository.RepositoryId, session.Repository.Keys, session.Store);
                    var fileResult = await engine.VerifyFileAsync(
                        FileVersionManifestCodec.Decode(read.Plaintext!), reader, cancellationToken).ConfigureAwait(false);

                    // Sealed content is a stated incapacity, not damage
                    // (ADR-0042): still not a success — the file was NOT
                    // verified — but never reported as corrupt.
                    output.WriteLine(fileResult.Ok
                        ? Strings.CliApplication_FileVerified
                        : fileResult.NeedsRestoreGrant
                            ? Strings.FormatCliApplication_FileNotChecked(fileResult.Detail)
                            : Strings.FormatCliApplication_FileFailed(fileResult.Detail));
                    return fileResult.Ok ? 0 : 2;
                }

                return await ReadThroughGatewayAsync(
                    parse,
                    (gateway, token) => gateway.VerifyAsync(parse.GetValue(levelOption)!, token),
                    cancellationToken).ConfigureAwait(false);
            }));
        }

        // -------------------------------------------------------- restore-file

        {
            var manifestOption = new Option<string?>("--manifest") { Description = "Hex object id of the file-version manifest to restore." };
            var snapshotOption = new Option<string?>("--snapshot") { Description = "Hex snapshot id — restores that snapshot's file." };
            var outputOption = new Option<string>("--output") { Description = "Destination path.", Required = true };
            var command = WithSession(new Command("restore-file", "Restore one file, verified per segment and by whole-file hash."));
            command.Options.Add(manifestOption);
            command.Options.Add(snapshotOption);
            command.Options.Add(outputOption);

            command.SetAction((parse, cancellationToken) => GuardAsync(async () =>
            {
                using var session = await OpenSessionAsync(parse, cancellationToken).ConfigureAwait(false);

                using var reader = new RepositoryReader(session.Repository.RepositoryId, session.Repository.Keys, session.Store, session.ReadAuthority);
                await reader.LoadBlobsAsync(cancellationToken).ConfigureAwait(false);

                // A manifest named alone says nothing of who captured it, nor
                // which folder holds it, so nothing names its ACL's accounts;
                // a snapshot names its device, by claim, as the executor
                // takes it (ADR-0020, ADR-0154), and the tree the file is
                // found in names them (ADR-0234 §4).
                ObjectId manifestId;
                var capturedHere = false;
                FolderAccountNames? names = null;
                if (parse.GetValue(manifestOption) is { } manifestHex)
                {
                    manifestId = ParseObjectId(manifestHex);
                }
                else if (parse.GetValue(snapshotOption) is { } snapshotHex)
                {
                    (manifestId, capturedHere, names) = await LocateSnapshotFileAsync(session, reader, snapshotHex, cancellationToken)
                        .ConfigureAwait(false);
                }
                else
                {
                    throw new CliFailureException(Strings.CliApplication_PassManifestObjectIdSnapshot);
                }

                var read = await reader.ReadSegmentAsync(manifestId, cancellationToken).ConfigureAwait(false);
                if (read.Outcome != RecordReadOutcome.Ok)
                {
                    throw new CliFailureException(Strings.FormatCliApplication_ManifestRecordFailedRead(read.Outcome));
                }

                var manifest = FileVersionManifestCodec.Decode(read.Plaintext!);
                var outputPath = Path.GetFullPath(parse.GetValue(outputOption)!);

                // Written whole beside the output and moved over whatever
                // stands there only once verified, as the executor lands a
                // file (ADR-0173 Amendment 1): a restore that fails leaves the
                // output as it was, and a link there is replaced, never
                // written through. The file is assembled in that spool itself,
                // so it is written once and needs no room but where it lands
                // (ADR-0173 Amendment 3).
                var spool = RestorePaths.SpoolBeside(outputPath, "restore");
                RestoreResult result;
                string? stays = null;
                try
                {
                    try
                    {
                        File.Delete(spool);
                        result = await new RestoreEngine(reader).AssembleFileAsync(manifest, spool, cancellationToken).ConfigureAwait(false);

                        if (result.Success)
                        {
                            RestorePaths.MoveOver(spool, outputPath);
                        }
                    }
                    finally
                    {
                        stays = Unspool(spool);
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // What the platform refused is what failed the restore,
                    // and a spool its folder keeps, as an append-only folder
                    // does, is named beside it (ADR-0180 Amendment 9).
                    throw new CliFailureException(
                        stays is null ? exception.Message : Strings.FormatCliApplication_SpoolStays(exception.Message, Path.GetFileName(spool), stays),
                        exception);
                }

                if (!result.Success)
                {
                    var refused = Strings.FormatCliApplication_RestoreRefused(result.FailureDetail);
                    throw new CliFailureException(
                        stays is null ? refused : Strings.FormatCliApplication_SpoolStays(refused, Path.GetFileName(spool), stays));
                }

                output.WriteLine(Strings.FormatCliApplication_FileRestored(OperationGateway.Count(result.Length), outputPath));
                var streamsWritten = await WriteBackStreamsAsync(reader, outputPath, manifest.Metadata, cancellationToken)
                    .ConfigureAwait(false);
                WriteBackMetadata(outputPath, manifest.Metadata, capturedHere, names, streamsWritten);

                // Its flags last, as the executor's go on (ADR-0180 Amendment 5).
                var wanted = MetadataRules.FileFlagsOf(manifest.Metadata, manifest.CaptureDiagnostics);
                var given = new MetadataWriter(MetadataTarget.ForLocalPlatform()).WriteFlags(outputPath, wanted, EntryKind.File);
                if (MetadataRules.FileFlagsNotApplied(wanted, given) is { } flags)
                {
                    output.WriteLine(flags);
                }

                return 0;
            }));

            // Metadata strictly after verified content, by the rule the
            // executor holds every item to (architecture 08 §3; ADR-0149),
            // and what did not land said in the receipt's words. The output
            // is a file whatever the manifest's kind.
            void WriteBackMetadata(
                string outputPath, EntryMetadata metadata, bool capturedHere, FolderAccountNames? names, bool streamsWritten)
            {
                var written = new MetadataWriter(MetadataTarget.ForLocalPlatform() with { CapturedHere = capturedHere })
                    .Write(outputPath, metadata, EntryKind.File, names);
                var applied = written.Applied | (streamsWritten ? CapturedMetadata.AlternateStreams : CapturedMetadata.None);
                if (MetadataRules.NotApplied(MetadataRules.Captured(metadata), applied) is { } left)
                {
                    var unapplied = string.Join(", ", left);
                    output.WriteLine(written.Detail is { } detail
                        ? Strings.FormatCliApplication_NotAppliedWhy(unapplied, detail)
                        : Strings.FormatCliApplication_NotApplied(unapplied));
                }
            }

            // A file's alternate streams, by the rule the recovery tool writes
            // them by, in the form the platform keeps them in, and before the
            // times, which writing one moves (ADR-0174 Amendment 2; ADR-0179
            // Amendment 1). Where the platform keeps them in no form, none is
            // asked for, and they are listed not applied.
            async ValueTask<bool> WriteBackStreamsAsync(
                RepositoryReader reader, string outputPath, EntryMetadata metadata, CancellationToken cancellationToken)
            {
                if (metadata.AlternateStreams.Count == 0
                    || await AlternateStreams.WriteBackOnThisPlatformAsync(
                        outputPath,
                        metadata,
                        async (objectId, token) =>
                        {
                            var read = await reader.ReadSegmentAsync(objectId, token).ConfigureAwait(false);
                            return read.Outcome == RecordReadOutcome.Ok
                                ? (read.Plaintext, null)
                                : ((byte[]?)null, Strings.FormatCliApplication_StreamRecordRead(read.Outcome));
                        },
                        calls: null,
                        cancellationToken).ConfigureAwait(false) is not { } left)
                {
                    return false;
                }

                foreach (var why in left)
                {
                    output.WriteLine(Strings.FormatCliApplication_StreamUnkept(why));
                }

                return left.Count == 0;
            }

            async ValueTask<(ObjectId File, bool CapturedHere, FolderAccountNames Names)> LocateSnapshotFileAsync(
                CliSession session, RepositoryReader reader, string snapshotHex, CancellationToken cancellationToken)
            {
                var wanted = Convert.FromHexString(snapshotHex);

                // The keys that name the snapshot are read first, and the rest
                // only once none of them holds it: a key is never evidence of
                // what is under it (ADR-0243 Amendment 1).
                IAsyncEnumerable<ObjectEntry> Listed(bool named) => session.Store
                    .ListAsync(ObjectPrefix.Parse("snapshots/"), ListOptions.Default, cancellationToken)
                    .Where(listed => (wanted.Length == 16 && MetadataStoreKeys.NamesSnapshot(listed.Key, wanted)) == named);

                foreach (var named in (bool[])[true, false])
                {
                    await foreach (var (entry, content) in ListingReadAhead.ReadAsync(
                        session.Store, Listed(named), ListingReadAhead.DefaultInFlight, cancellationToken).ConfigureAwait(false))
                    {
                        if (content is null)
                        {
                            continue;
                        }

                        var record = StandaloneRecordFraming.Parse(content);
                        var metadataKey = session.Repository.Keys.DeriveClassKey(BlobClass.Metadata, record.KeyGeneration);
                        if (!StandaloneRecordCipher.TryOpen(record, session.Repository.RepositoryId, metadataKey, out var plaintext))
                        {
                            error.WriteLine(Strings.FormatCliApplication_SnapshotFailedAuthentication(entry.Key.Value));
                            continue;
                        }

                        var decoded = SnapshotManifestCodec.Decode(plaintext);
                        if (!decoded.Manifest.SnapshotId.Span.SequenceEqual(wanted))
                        {
                            continue;
                        }

                        var treeRead = await reader.ReadSegmentAsync(decoded.Manifest.RootTree, cancellationToken).ConfigureAwait(false);
                        if (treeRead.Outcome != RecordReadOutcome.Ok)
                        {
                            throw new CliFailureException(Strings.FormatCliApplication_SnapshotSRootTreeFailed(treeRead.Outcome));
                        }

                        // The file is the head's, so the head names its ACL's
                        // accounts, as a reader of the manifest holding an entry
                        // takes them (specification 06 §5.1).
                        var tree = TreeManifestCodec.Decode(treeRead.Plaintext!);
                        var file = tree.Entries.FirstOrDefault(treeEntry => treeEntry.EntryKind == EntryKind.File)
                            ?? throw new CliFailureException(Strings.CliApplication_SnapshotSTreeHoldsNo);
                        return (
                            file.ObjectId,
                            decoded.Manifest.DeviceId.Span.SequenceEqual(session.DeviceId),
                            FolderAccountNames.Of(tree.AccountNames ?? []));
                    }
                }

                throw new CliFailureException(Strings.FormatCliApplication_NoSnapshotExistsRepository(snapshotHex));
            }
        }

        // -------------------------------------------------------------- backup

        {
            var rootArgument = new Argument<string?>("root")
            {
                Description = "Directory to back up. Omit when --set names a configured backup set.",
                Arity = ArgumentArity.ZeroOrOne,
            };
            var setOption = new Option<string?>("--set") { Description = "Name of a configured backup set (config.json)." };
            var includeOption = new Option<string[]>("--include") { Description = "rules-v1 include rule (repeatable).", AllowMultipleArgumentsPerToken = true };
            var excludeOption = new Option<string[]>("--exclude") { Description = "rules-v1 exclude rule (repeatable).", AllowMultipleArgumentsPerToken = true };
            var fullOption = new Option<bool>("--full") { Description = "Ignore the prior snapshot; read every file. Walks every folder too, so --walk-all adds nothing to it." };
            var walkAllOption = new Option<bool>("--walk-all") { Description = "Walk every folder, finding changes the change journal missed, without re-reading unchanged files." };
            var command = WithRemoteCapableSession(new Command("backup", "Back up a directory tree as a snapshot (incremental against the latest catalogue snapshot). With --set and no --repo, asks the running service to run that configured set — locally, or on the remote one named by --connect."));
            command.Arguments.Add(rootArgument);
            command.Options.Add(setOption);
            command.Options.Add(includeOption);
            command.Options.Add(excludeOption);
            command.Options.Add(fullOption);
            command.Options.Add(walkAllOption);
            command.Options.Add(directOption);

            command.SetAction((parse, cancellationToken) => GuardAsync(async () =>
            {
                // The one verb that both writes and has a service equivalent, so
                // the one whose side has to be resolved rather than assumed
                // (ADR-0028 §3). Everything the sides do differently lives
                // behind the gateway; what is left here is the same either way —
                // a remote service, like a local one, runs only a configured set.
                //
                // Naming no repository asks the local service, exactly as the
                // read verbs do: "the CLI connects to the service when one is
                // running", and a backup is the command an operator most often
                // wants that way. Requiring --repo here meant requiring the
                // flag for direct mode in order to ask the service — and the
                // service, holding the writer role, would then refuse it.
                var remote = ResolveRemote(parse, parse.GetValue(directOption));
                var gateway = remote is { } target
                    ? await OperationGateway.OpenForRemoteAsync(
                        target.Host, target.Port, target.State, target.Fingerprint, cancellationToken).ConfigureAwait(false)
                    : parse.GetValue(repoOption) is not { Length: > 0 } && !parse.GetValue(directOption)
                    ? await OperationGateway.OpenServiceOnlyAsync(
                        parse.GetValue(stateOption), cancellationToken).ConfigureAwait(false)
                    : await OperationGateway.OpenForWriteAsync(
                        Repo(parse),
                        PassphraseEnv(parse),
                        parse.GetValue(stateOption),
                        parse.GetValue(directOption),
                        cancellationToken,
                        sessionLogger).ConfigureAwait(false);

                await using (gateway.ConfigureAwait(false))
                {
                    error.WriteLine(gateway.Mode);

                    var outcome = await gateway.RunBackupAsync(
                        new BackupRequest
                        {
                            SetName = parse.GetValue(setOption),
                            Root = parse.GetValue(rootArgument),
                            IncludeRules = parse.GetValue(includeOption) ?? [],
                            ExcludeRules = parse.GetValue(excludeOption) ?? [],
                            Full = parse.GetValue(fullOption),
                            WalkInFull = parse.GetValue(walkAllOption),
                        },
                        cancellationToken).ConfigureAwait(false);

                    foreach (var line in outcome.Lines)
                    {
                        output.WriteLine(line);
                    }

                    return outcome.Ok ? 0 : 2;
                }
            }));
        }

        // ----------------------------------------------------------- snapshots

        {
            var command = WithRemoteCapableSession(new Command("snapshots", "List the catalogue's known snapshots, newest first. With --connect, lists the remote service's snapshots."));

            command.SetAction((parse, cancellationToken) => GuardAsync(async () =>
            {
                // The service carries no signature state on the wire, so a
                // service-answered listing — local or remote — shows the file
                // count where the catalogue's own shows the signature column.
                int RenderServiceSnapshots(SnapshotsResult result)
                {
                    if (result.Snapshots.Count == 0)
                    {
                        output.WriteLine(Strings.CliApplication_NoSnapshotsService);
                        return 0;
                    }

                    foreach (var snapshot in result.Snapshots)
                    {
                        output.WriteLine(DescribeSnapshot(snapshot));
                    }

                    return 0;
                }

                if (ResolveRemote(parse, direct: false) is { } target)
                {
                    error.WriteLine(Strings.FormatOperationGateway_ModeRemote(target.Host, target.Port));
                    return RenderServiceSnapshots(await QueryRemoteAsync<SnapshotsResult>(
                        target, new ListSnapshotsCommand(), cancellationToken).ConfigureAwait(false));
                }

                // No repository named: service-only, against the shared
                // default installation (FR-SVC-016).
                if (parse.GetValue(repoOption) is not { Length: > 0 })
                {
                    return RenderServiceSnapshots(await QueryLocalServiceAsync<SnapshotsResult>(
                        parse.GetValue(stateOption), new ListSnapshotsCommand(), cancellationToken)
                        .ConfigureAwait(false));
                }

                using var session = await OpenSessionAsync(parse, cancellationToken).ConfigureAwait(false);
                using var catalogue = Catalogue.Open(session.CataloguePath, session.Repository.RepositoryId, catalogueLogger);

                var snapshots = catalogue.EnumerateSnapshots();
                if (snapshots.Count == 0)
                {
                    output.WriteLine(Strings.CliApplication_NoSnapshotsCatalogue);
                    return 0;
                }

                foreach (var snapshot in snapshots)
                {
                    var when = DateTimeOffset.FromUnixTimeMilliseconds((long)snapshot.CapturedAt)
                        .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                    var status = CaptureWord(snapshot.CaptureStatus);
                    var signature = SignatureWord(snapshot.SignatureState);
                    output.WriteLine(
                        $"{Hex(snapshot.SnapshotId)}  {when}  {status,-8}  {signature,-10}  " +
                        ConsistencyWord(snapshot.ConsistencyMethod) +
                        (DescribeClock(snapshot.ObservedClockSkewMs) is { } clock ? $"  {clock}" : string.Empty));
                }

                return 0;
            }));
        }

        // ---------------------------------------------------------------- jobs

        {
            var jobArgument = new Argument<string?>("job")
            {
                Description = "A job id from the listing; omit for the history.",
                Arity = ArgumentArity.ZeroOrOne,
            };
            var limitOption = new Option<int>("--limit")
            {
                Description = "Newest history rows to show (default 50).",
                DefaultValueFactory = _ => 50,
            };
            var changesOption = new Option<bool>("--changes")
            {
                Description = "With a job id: what the run changed against the set's previous snapshot.",
            };
            var failuresOption = new Option<bool>("--failures")
            {
                Description = "With a job id: the run's capture failures — each path with its typed reason.",
            };
            var command = WithRemoteCapableSession(new Command("jobs",
                "The job journal: what each backup run did. Lists the history, or reports one run by id. " +
                "Needs a running service — the journal is written by it, so there is no direct-mode reading " +
                "of somebody else's live state. With --connect, asks the remote service."));
            command.Arguments.Add(jobArgument);
            command.Options.Add(limitOption);
            command.Options.Add(changesOption);
            command.Options.Add(failuresOption);

            command.SetAction((parse, cancellationToken) => GuardAsync(async () =>
            {
                var jobId = parse.GetValue(jobArgument);
                var wantChanges = parse.GetValue(changesOption);
                var wantFailures = parse.GetValue(failuresOption);
                if ((wantChanges || wantFailures) && jobId is null)
                {
                    throw new CliFailureException(
                        Strings.CliApplication_ChangesNeedJobId);
                }

                if (wantChanges || wantFailures)
                {
                    // A run's files are the backup's, so they are read through a
                    // source of the run's set the passphrase unlocked
                    // (FR-WOR-007), closed again once they are printed.
                    async Task<TResult> AskUnlockedAsync<TResult>(PassphraseAsk ask, Func<string, ServiceCommand> detailCommand)
                        where TResult : ServiceResult =>
                        await WithServiceAsync(parse, async client =>
                        {
                            var journal = await AskAsync<JobsResult>(
                                client, new ListJobsCommand(ActiveOnly: false), cancellationToken).ConfigureAwait(false);
                            var run = journal.Jobs.FirstOrDefault(row => row.Id == jobId)
                                ?? throw new CliFailureException(Strings.FormatCliApplication_NoJobJournal(jobId));
                            var source = await GrantedSources.OpenAsync(
                                client, parse.GetValue(passphraseEnvOption), ask,
                                set => set.Id == run.BackupSetId, cancellationToken).ConfigureAwait(false);
                            try
                            {
                                return await AskAsync<TResult>(client, detailCommand(source.SourceId), cancellationToken)
                                    .ConfigureAwait(false);
                            }
                            finally
                            {
                                await GrantedSources.CloseAsync(client, source.SourceId).ConfigureAwait(false);
                            }
                        }, cancellationToken).ConfigureAwait(false);

                    if (wantChanges)
                    {
                        var changes = await AskUnlockedAsync<JobChangesResult>(
                            PassphraseAsk.RunChanges, source => new JobChangesCommand(jobId!, Source: source)).ConfigureAwait(false);
                        output.WriteLine(changes.BaselineSnapshotId is { } baseline
                            ? Strings.FormatCliApplication_JobChangesVersus(baseline, OperationGateway.Count(changes.Unchanged))
                            : Strings.CliApplication_JobChangesFirstBackup);
                        foreach (var (count, bucket) in new (Func<object?, string>, ChangeBucketDescriptor)[]
                        {
                            (Strings.FormatCliApplication_JobChangesNew, changes.New),
                            (Strings.FormatCliApplication_JobChangesChanged, changes.Changed),
                            (Strings.FormatCliApplication_JobChangesRemoved, changes.Removed),
                        })
                        {
                            if (bucket.Count == 0)
                            {
                                continue;
                            }

                            output.WriteLine(count(OperationGateway.Count(bucket.Count)));
                            foreach (var path in bucket.Sample)
                            {
                                output.WriteLine($"  {path}");
                            }

                            if (bucket.Count > bucket.Sample.Count)
                            {
                                output.WriteLine(Strings.FormatCliApplication_JobAndMore(OperationGateway.Count(bucket.Count - bucket.Sample.Count)));
                            }
                        }
                    }

                    if (wantFailures)
                    {
                        var failures = await AskUnlockedAsync<JobFailuresResult>(
                            PassphraseAsk.RunFailures, source => new JobFailuresCommand(jobId!, Source: source)).ConfigureAwait(false);
                        output.WriteLine(Strings.FormatCliApplication_JobFailures(OperationGateway.Count(failures.Failures)));
                        foreach (var failure in failures.Sample)
                        {
                            output.WriteLine($"  {failure.Path}");
                            output.WriteLine($"    {failure.Reason} — {failure.Detail}");
                        }

                        if (failures.Failures > failures.Sample.Count)
                        {
                            output.WriteLine(Strings.FormatCliApplication_JobAndMore(OperationGateway.Count(failures.Failures - failures.Sample.Count)));
                        }
                    }

                    return 0;
                }

                int Render(JobsResult result)
                {
                    if (jobId is null)
                    {
                        if (result.Jobs.Count == 0)
                        {
                            output.WriteLine(Strings.CliApplication_NoJobs);
                            return 0;
                        }

                        foreach (var job in result.Jobs.Reverse())
                        {
                            output.WriteLine(DescribeJobRow(job));
                        }

                        return 0;
                    }

                    if (result.Jobs.FirstOrDefault(job => job.Id == jobId) is not { } row)
                    {
                        throw new CliFailureException(Strings.FormatCliApplication_NoJobJournalJobs(jobId));
                    }

                    // The run's report, in the direct-mode backup report's
                    // voice. A row from before the run record existed
                    // (pre-1.22) has no numbers — say so rather than
                    // printing invented zeroes.
                    var report = new List<string>
                    {
                        Strings.FormatCliApplication_JobState(ServiceGateway.StateWord(row.State)),
                        Strings.FormatCliApplication_JobStarted(DateTimeOffset.FromUnixTimeMilliseconds((long)row.StartedAt)
                            .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
                        Strings.FormatCliApplication_JobTook(TimeSpan.FromMilliseconds(Math.Max(0, (double)(row.UpdatedAt - row.StartedAt)))
                            .ToString("hh\\:mm\\:ss", CultureInfo.InvariantCulture)),
                    };

                    if (row.FilesDone is not null || row.FilesSeen is not null)
                    {
                        var done = OperationGateway.Count(row.FilesDone ?? 0);
                        var reused = OperationGateway.Count(row.FilesReused ?? 0);
                        var failed = OperationGateway.Count(row.FilesFailed ?? 0);
                        report.Add(row.TotalFiles is { } totalFiles
                            ? Strings.FormatCliApplication_JobFilesPlanned(done, OperationGateway.Count(totalFiles), reused, failed)
                            : Strings.FormatCliApplication_JobFiles(done, reused, failed));
                        report.Add(Strings.FormatCliApplication_JobBytes(
                            OperationGateway.Count(row.BytesSeen ?? 0), OperationGateway.Count(row.BytesStored ?? 0)));
                        if (row.BytesBackedUp is { } backedUp)
                        {
                            report.Add(row.TotalBytes is { } plannedBytes
                                ? Strings.FormatCliApplication_JobBackedUpPlanned(OperationGateway.Count(backedUp), OperationGateway.Count(plannedBytes))
                                : Strings.FormatCliApplication_JobBackedUp(OperationGateway.Count(backedUp)));
                        }

                        if (row.FilesBackedUp is { } stored)
                        {
                            report.Add(row.TotalFiles is { } plannedFiles
                                ? Strings.FormatCliApplication_JobStoredPlanned(OperationGateway.Count(stored), OperationGateway.Count(plannedFiles))
                                : Strings.FormatCliApplication_JobStored(OperationGateway.Count(stored)));
                        }
                    }
                    else
                    {
                        report.Add(Strings.CliApplication_JobPredatesRecord);
                    }

                    report.Add(row.SnapshotId is { } committed
                        ? Strings.FormatCliApplication_JobSnapshot(committed)
                        : Strings.CliApplication_JobNoSnapshot);
                    report.Add(Strings.FormatCliApplication_JobDetail(row.Detail));
                    foreach (var line in report)
                    {
                        output.WriteLine(line);
                    }

                    return 0;
                }

                // A named job may be older than any sensible page, so the
                // by-id form asks unbounded; the listing asks for its page.
                var ask = new ListJobsCommand(ActiveOnly: false, Limit: jobId is null ? parse.GetValue(limitOption) : null);

                if (ResolveRemote(parse, direct: false) is { } target)
                {
                    error.WriteLine(Strings.FormatOperationGateway_ModeRemote(target.Host, target.Port));
                    return Render(await QueryRemoteAsync<JobsResult>(target, ask, cancellationToken).ConfigureAwait(false));
                }

                return Render(await QueryLocalServiceAsync<JobsResult>(
                    parse.GetValue(stateOption), ask, cancellationToken).ConfigureAwait(false));
            }));
        }

        // ------------------------------------------------------------------ ls

        {
            var snapshotArgument = new Argument<string>("snapshot") { Description = "Hex snapshot id." };
            var pathArgument = new Argument<string?>("path")
            {
                Description = "Directory path within the snapshot; omit for the root.",
                Arity = ArgumentArity.ZeroOrOne,
            };
            var command = WithRemoteCapableSession(new Command("ls", "List a directory within a snapshot, from the catalogue. With --connect, lists it from the remote service."));
            command.Arguments.Add(snapshotArgument);
            command.Arguments.Add(pathArgument);

            command.SetAction((parse, cancellationToken) => GuardAsync(async () =>
            {
                if (ResolveRemote(parse, direct: false) is not null)
                {
                    // A snapshot's files are named only through a source the
                    // passphrase unlocked (FR-WOR-007), closed once listed.
                    var snapshot = parse.GetValue(snapshotArgument)!;
                    var result = await WithServiceAsync(parse, async client =>
                    {
                        var source = await GrantedSources.OpenHoldingAsync(
                            client, parse.GetValue(passphraseEnvOption), PassphraseAsk.SnapshotListing, snapshot, destination: null,
                            cancellationToken)
                            .ConfigureAwait(false);
                        try
                        {
                            return await AskAsync<DirectoryResult>(
                                client,
                                new ListDirectoryCommand(snapshot, parse.GetValue(pathArgument), Source: source.SourceId),
                                cancellationToken).ConfigureAwait(false);
                        }
                        finally
                        {
                            await GrantedSources.CloseAsync(client, source.SourceId).ConfigureAwait(false);
                        }
                    }, cancellationToken).ConfigureAwait(false);

                    // The service names each entry by its leaf; a size is shown
                    // only for files, as on the local path.
                    foreach (var entry in result.Entries)
                    {
                        var entryKind = KindColumn(entry.Kind);
                        var entrySize = entry.Kind == "file"
                            ? entry.Length.ToString(CultureInfo.InvariantCulture)
                            : string.Empty;
                        output.WriteLine($"{entryKind}  {entrySize,12}  {entry.Name}");
                    }

                    return 0;
                }

                using var session = await OpenSessionAsync(parse, cancellationToken).ConfigureAwait(false);
                using var catalogue = Catalogue.Open(session.CataloguePath, session.Repository.RepositoryId, catalogueLogger);

                var snapshotId = Convert.FromHexString(parse.GetValue(snapshotArgument)!);
                var path = parse.GetValue(pathArgument) ?? string.Empty;

                var entries = catalogue.ListDirectory(snapshotId, path);
                if (entries.Count == 0)
                {
                    // An empty listing is ambiguous, so it is never reported
                    // as success without establishing which emptiness it is.
                    // Checking the snapshot first matters: the path guard
                    // below only runs when a path was given, so listing the
                    // ROOT of a snapshot that does not exist used to print
                    // nothing and exit 0 — indistinguishable, to a script,
                    // from an empty backup.
                    if (!catalogue.EnumerateSnapshots().Any(
                            snapshot => snapshot.SnapshotId.Span.SequenceEqual(snapshotId)))
                    {
                        throw new CliFailureException(Strings.FormatCliApplication_SnapshotNotCatalogue(Hex(snapshotId)));
                    }

                    if (path.Length > 0 && catalogue.LookupPath(snapshotId, path) is null)
                    {
                        throw new CliFailureException(Strings.FormatCliApplication_DoesNotExistSnapshot(path, Hex(snapshotId)));
                    }
                }

                foreach (var entry in entries)
                {
                    var kind = KindColumn(entry.EntryKind);
                    var size = entry.LogicalLength is { } length
                        ? length.ToString(CultureInfo.InvariantCulture)
                        : string.Empty;
                    output.WriteLine($"{kind}  {size,12}  {entry.Path}");
                }

                return 0;
            }));
        }

        // ------------------------------------------------------------- restore

        {
            var snapshotArgument = new Argument<string>("snapshot") { Description = "Hex snapshot id." };
            var pathArgument = new Argument<string[]>("path")
            {
                Description = "Paths within the snapshot to restore, one or several; omit for everything.",
                Arity = ArgumentArity.ZeroOrMore,
            };
            var outputOption = new Option<string?>("--output") { Description = "Destination directory, needed unless --target original. With --connect this is a path on the service's machine (ADR-0028 §6) — the console is told where, never sent the files." };
            var targetOption = new Option<string?>("--target")
            {
                Description = "folder, the default, restores under --output; original puts each file back where it was "
                    + "captured, as the snapshot's set's configured roots say.",
            };
            targetOption.AcceptOnlyFromAmong("folder", "original");
            var existingOption = new Option<string?>("--existing")
            {
                Description = "What to do about a file in the way: moved aside by default; rename keeps it and writes the "
                    + "restored copy beside it; overwrite replaces it.",
            };
            existingOption.AcceptOnlyFromAmong("rename", "overwrite");
            var inPlaceOption = new Option<bool>("--in-place")
            {
                Description = "Through the service, land where --output points rather than in a quarantine folder of the "
                    + "run's own. In direct mode a restore lands in place either way.",
            };
            var ignoreFreeSpaceOption = new Option<bool>("--ignore-free-space")
            {
                Description = "Restore even when the destination looks too small. Without it, a restore that will not fit "
                    + "is refused before anything is written; a volume that compresses what it stores can hold more than the estimate.",
            };
            var acknowledgeWiderAccessOption = new Option<bool>("--acknowledge-wider-access")
            {
                Description = "Restore even where a folder would open a file wider than it was: its security descriptor names "
                    + "an account this machine does not know, so it is not written, and the folder gives some account access "
                    + "the file's own did not. Without it, such a restore is refused before anything is written.",
            };
            var planOption = new Option<bool>("--plan")
            {
                Description = "Say what the restore would do and restore nothing: what it writes and reads, whether it fits, "
                    + "and what it could not bring back. Exits non-zero unless the restore would bring back every file, fit, "
                    + "and open none wider than it was.",
            };
            var exportOption = new Option<string?>("--export")
            {
                Description = "Keep the plan in this file as JSON as well as printing it; implies --plan, so nothing is "
                    + "restored. A file already there is refused and left alone.",
            };
            var resumeOption = new Option<string?>("--resume")
            {
                Description = "Resume a restore cut short: leave each file already holding the snapshot's content as it "
                    + "stands, and restore the rest. Through the service, name the run, as the folder it landed in under "
                    + ".fbp-quarantine is named; in direct mode it lands in place and names none.",
                Arity = ArgumentArity.ZeroOrOne,
            };
            var asPlannedOption = new Option<string?>("--as-planned")
            {
                Description = "Restore only as the plan kept in this file says: the run it was kept for, and only while "
                    + "planning it again says what the kept plan said. Otherwise nothing is restored, and what changed is said.",
            };
            var fromOption = new Option<string>("--from")
            {
                Description = "Read the backup from this destination's copy rather than the set's own archive, as the "
                    + "console's source step does; through the service only. The plan says when the backup is not yet "
                    + "proven there.",
            };
            var command = WithRemoteCapableSession(new Command(
                "restore", "Restore a snapshot (or a path within it), each file verified per segment and by whole-file hash."));
            command.Arguments.Add(snapshotArgument);
            command.Arguments.Add(pathArgument);
            command.Options.Add(outputOption);
            command.Options.Add(targetOption);
            command.Options.Add(existingOption);
            command.Options.Add(inPlaceOption);
            command.Options.Add(ignoreFreeSpaceOption);
            command.Options.Add(acknowledgeWiderAccessOption);
            command.Options.Add(planOption);
            command.Options.Add(exportOption);
            command.Options.Add(resumeOption);
            command.Options.Add(asPlannedOption);
            command.Options.Add(fromOption);
            command.Options.Add(directOption);

            command.SetAction((parse, cancellationToken) => GuardAsync(() =>
            {
                // First, before anything is asked: a file already where the
                // plan is to be kept is somebody's.
                var export = parse.GetValue(exportOption) is { Length: > 0 } named ? Path.GetFullPath(named) : null;
                if (export is not null && !RestorePlanExport.IsFree(export))
                {
                    throw new CliFailureException(RestorePlanExport.Refusal(export));
                }

                // A kept plan is of a run a person approves before it begins,
                // and a resume continues one already begun; a resume is
                // planned, and not kept (ADR-0120).
                var resume = parse.GetResult(resumeOption) is not null;
                if (resume && export is not null)
                {
                    throw new CliFailureException(Strings.CliApplication_AResumeIsNotKept);
                }

                // Where it lands: a folder named, or where each file was
                // captured, never both.
                var target = parse.GetValue(targetOption);
                var output = parse.GetValue(outputOption);
                if (target == "original" && output is not null)
                {
                    throw new CliFailureException(Strings.CliApplication_OriginalTakesNoOutput);
                }

                if (target != "original" && output is null)
                {
                    throw new CliFailureException(Strings.CliApplication_RestoreNeedsAnOutput);
                }

                // One path is asked as version 1 of a kept plan asked it, so
                // a plan of one path reads back the same to an older reader.
                var paths = parse.GetValue(pathArgument) ?? [];
                var asked = new RestoreRequest(
                    parse.GetValue(snapshotArgument)!,
                    paths.Length == 1 ? paths[0] : null,
                    output ?? string.Empty,
                    parse.GetValue(ignoreFreeSpaceOption),
                    export,
                    resume,
                    parse.GetValue(resumeOption),
                    Paths: paths.Length > 1 ? paths : null,
                    Target: target,
                    Existing: parse.GetValue(existingOption),
                    InPlace: parse.GetValue(inPlaceOption),
                    AcknowledgeWiderAccess: parse.GetValue(acknowledgeWiderAccessOption),
                    From: parse.GetValue(fromOption));

                // A kept plan is read and held to the run asked before
                // anything is asked of the repository or the service.
                KeptPlan? asPlanned = null;
                if (parse.GetValue(asPlannedOption) is { Length: > 0 } keptFile)
                {
                    if (resume || parse.GetValue(planOption) || export is not null)
                    {
                        throw new CliFailureException(Strings.CliApplication_AsPlannedIsARun);
                    }

                    asPlanned = ReadKeptPlan(keptFile, asked);
                }

                return ReadThroughGatewayAsync(
                    parse,
                    async (gateway, token) =>
                    {
                        var request = asked;
                        if (parse.GetValue(planOption) || export is not null)
                        {
                            return await gateway.PlanRestoreAsync(request, token).ConfigureAwait(false);
                        }

                        if (asPlanned is null)
                        {
                            return await gateway.RestoreAsync(request, token).ConfigureAwait(false);
                        }

                        // Planned again and held to the kept plan; run only
                        // where nothing a person approved has changed.
                        var held = await gateway.PlanRestoreAsync(request with { AsPlanned = asPlanned }, token)
                            .ConfigureAwait(false);
                        if (!held.Ok)
                        {
                            return held;
                        }

                        var restored = await gateway.RestoreAsync(request, token).ConfigureAwait(false);
                        return restored with { Lines = [.. held.Lines, .. restored.Lines] };
                    },
                    cancellationToken);
            }));
        }

        // ------------------------------------------------------ restore-resume

        {
            var runArgument = new Argument<string?>("run")
            {
                Description = "The run to resume, as the list names it; omit to list the runs left unfinished.",
                Arity = ArgumentArity.ZeroOrOne,
            };
            var forgetOption = new Option<bool>("--forget")
            {
                Description = "Let the run go rather than resume it: the service names it no more, and what it landed "
                    + "stays where it landed.",
            };
            var forgetAllOption = new Option<bool>("--forget-all")
            {
                Description = "Let every run left unfinished go at once (ADR-0162), each by its name as --forget lets one "
                    + "go: the service names them no more, and what each landed stays where it landed.",
            };
            var olderThanOption = new Option<int?>("--older-than-days")
            {
                Description = "With --forget-all, let go only the runs that began more than this many days ago (ADR-0165); "
                    + "every other stays, and its parts with it.",
            };
            var ignoreFreeSpaceOption = new Option<bool>("--ignore-free-space")
            {
                Description = "Resume even when the destination looks too small, as restore takes it.",
            };
            var acknowledgeWiderAccessOption = new Option<bool>("--acknowledge-wider-access")
            {
                Description = "Resume even where a folder would open a file wider than it was, as restore takes it. The "
                    + "run's own acknowledgement is not kept, so a resume asks for it again.",
            };
            var planOption = new Option<bool>("--plan")
            {
                Description = "Say what the resume would do and resume nothing: what it would write and read, whether it "
                    + "fits, and how many files the run already landed.",
            };
            var resumeFromOption = new Option<string>("--from")
            {
                Description = "Read the run's backup from this destination's copy rather than the set's own archive, as "
                    + "the console's source step lets a resume. The plan says when the backup is not yet proven there.",
            };
            var command = WithRemoteCapableSession(new Command(
                "restore-resume",
                "Resume a restore the service began and has not seen finish, by its name alone: it is run again as it "
                + "was asked, leaving what it landed. With no run, list the runs left unfinished. Through the service only."));
            command.Arguments.Add(runArgument);
            command.Options.Add(forgetOption);
            command.Options.Add(forgetAllOption);
            command.Options.Add(olderThanOption);
            command.Options.Add(ignoreFreeSpaceOption);
            command.Options.Add(acknowledgeWiderAccessOption);
            command.Options.Add(planOption);
            command.Options.Add(resumeFromOption);
            command.Options.Add(directOption);

            command.SetAction((parse, cancellationToken) => GuardAsync(() =>
            {
                var run = parse.GetValue(runArgument);
                var forget = parse.GetValue(forgetOption);
                var plan = parse.GetValue(planOption);
                var forgetAll = parse.GetValue(forgetAllOption);
                var olderThanDays = parse.GetValue(olderThanOption);
                var from = parse.GetValue(resumeFromOption);

                // A list of runs and a letting go read no backup, so there is
                // nowhere for them to read it from. Letting every run go names
                // none, so no run named covers it.
                if (from is not null && (run is null || forget))
                {
                    throw new CliFailureException(Strings.CliApplication_FromReadsAResume);
                }

                if (forgetAll && (run is not null || forget || plan))
                {
                    throw new CliFailureException(Strings.CliApplication_ForgetAllNamesNoRestoreRun);
                }

                if (olderThanDays is not null && !forgetAll)
                {
                    throw new CliFailureException(Strings.CliApplication_OlderThanDaysSaysWhichRuns);
                }

                if (olderThanDays is <= 0)
                {
                    throw new CliFailureException(Strings.CliApplication_OlderThanDaysTakesAtLeastOne);
                }

                if (run is null && forget)
                {
                    throw new CliFailureException(Strings.CliApplication_ForgetNamesTheRun);
                }

                if (run is null && plan)
                {
                    throw new CliFailureException(Strings.CliApplication_PlanNamesTheRun);
                }

                if (forget && plan)
                {
                    throw new CliFailureException(Strings.CliApplication_ALetGoIsNotPlanned);
                }

                return ReadThroughGatewayAsync(
                    parse,
                    (gateway, token) => forgetAll
                        ? gateway.ForgetRestoreRunsAsync(olderThanDays, token)
                        : run is null
                        ? gateway.RestoreRunsAsync(token)
                        : forget
                            ? gateway.ForgetRestoreRunAsync(run, token)
                            : plan
                                ? gateway.PlanResumeRestoreAsync(run, from, token)
                                : gateway.ResumeRestoreAsync(
                                    run, parse.GetValue(ignoreFreeSpaceOption), parse.GetValue(acknowledgeWiderAccessOption), from, token),
                    cancellationToken);
            }));
        }

        // --------------------------------------------------------------- check

        {
            var levelOption = new Option<string>("--level")
            {
                Description = "Blob verification level: locator | digest | records (05 §8).",
                DefaultValueFactory = _ => "digest",
            };
            var command = WithRemoteCapableSession(new Command(
                "check", "Repository health: blob verification sweep, journal survey, and the catalogue's damage findings."));
            command.Options.Add(levelOption);
            command.Options.Add(directOption);

            command.SetAction((parse, cancellationToken) => GuardAsync(() => ReadThroughGatewayAsync(
                parse,
                (gateway, token) => gateway.CheckAsync(parse.GetValue(levelOption)!, token),
                cancellationToken)));
        }

        // ----------------------------------------------------------------- sync

        {
            var setOption = new Option<string>("--set")
            {
                Description = "Sync only this backup set; every configured set otherwise.",
            };
            var destinationOption = new Option<string>("--destination")
            {
                Description = "Sync only this declared destination; each set's every destination otherwise.",
            };
            var command = WithRemoteCapableSession(new Command(
                "sync",
                "Converge declared destinations now, outside the schedule (ADR-0034 §3) — one pass per (set, destination) pair, answered from the sync ledger."));
            command.Options.Add(setOption);
            command.Options.Add(destinationOption);
            command.Options.Add(directOption);

            command.SetAction((parse, cancellationToken) => GuardAsync(() => ReadThroughGatewayAsync(
                parse,
                (gateway, token) => gateway.SyncAsync(
                    parse.GetValue(setOption), parse.GetValue(destinationOption), token),
                cancellationToken)));
        }

        // -------------------------------------------------------------- changes

        {
            var setOption = new Option<string>("--set")
            {
                Description = "Compare only this backup set; the default (first) set otherwise.",
            };
            var limitOption = new Option<int?>("--limit")
            {
                Description = "The most paths listed per bucket; counts stay exact past it.",
            };
            var command = WithRemoteCapableSession(new Command(
                "changes",
                "What changed under a set's source since its last backup (ADR-0038): new, updated, moved, "
                + "deleted, and files the rules no longer include. Read-only; nothing is captured."));
            command.Options.Add(setOption);
            command.Options.Add(limitOption);
            command.Options.Add(directOption);

            command.SetAction((parse, cancellationToken) => GuardAsync(() => ReadThroughGatewayAsync(
                parse,
                (gateway, token) => gateway.PreviewSetChangesAsync(
                    parse.GetValue(setOption), parse.GetValue(limitOption), token),
                cancellationToken)));
        }

        // -------------------------------------------------- verify-destination

        {
            var setOption = new Option<string>("--set")
            {
                Description = "Verify only this backup set; every configured set otherwise.",
            };
            var destinationOption = new Option<string>("--destination")
            {
                Description = "Verify only this declared destination; each set's every destination otherwise.",
            };
            var fullOption = new Option<bool>("--full")
            {
                Description = "Read every stored object now, rather than the next bounded segment (FR-VER-004).",
            };
            var probeOption = new Option<bool>("--probe")
            {
                Description =
                    "Read nothing: confirm only that the destination could take a backup — the address works, "
                    + "the directory exists and accepts writes, or the peer is reachable and honours the grant.",
            };
            var command = WithRemoteCapableSession(new Command(
                "verify-destination",
                "Ask what a destination can still be trusted for (peer-protocol 04): --probe confirms it could "
                + "take a backup, the default re-reads a bounded segment of its stored bytes, --full re-reads "
                + "every one. `verify` sweeps this hub's own archives instead."));
            command.Options.Add(setOption);
            command.Options.Add(destinationOption);
            command.Options.Add(fullOption);
            command.Options.Add(probeOption);
            command.Options.Add(directOption);

            command.SetAction((parse, cancellationToken) => GuardAsync(() => ReadThroughGatewayAsync(
                parse,
                (gateway, token) => gateway.VerifyDestinationAsync(
                    parse.GetValue(setOption), parse.GetValue(destinationOption), parse.GetValue(fullOption),
                    parse.GetValue(probeOption), token),
                cancellationToken)));
        }

        // ---------------------------------------------------------------- drill

        {
            var setOption = new Option<string>("--set")
            {
                Description = "Drill only this backup set; every configured set otherwise.",
            };
            var destinationOption = new Option<string>("--destination")
            {
                Description = "Drill only this declared destination; each set's every destination otherwise.",
            };
            var command = WithRemoteCapableSession(new Command(
                "drill",
                "Run a restore drill now, outside its cadence (FR-DRL-003): restore a sample of files from each "
                + "destination's own copy, the way a stranger would open it, and record the answer where the "
                + "scheduled drill records it. Exits non-zero unless every pair asked about was drilled and restored."));
            command.Options.Add(setOption);
            command.Options.Add(destinationOption);
            command.Options.Add(directOption);

            command.SetAction((parse, cancellationToken) => GuardAsync(() => ReadThroughGatewayAsync(
                parse,
                (gateway, token) => gateway.DrillAsync(
                    parse.GetValue(setOption), parse.GetValue(destinationOption), token),
                cancellationToken)));
        }

        // --------------------------------------------------------- notice-names

        {
            var noticeArgument = new Argument<string>("notice")
            {
                Description = "The notice, by the identifier the notices listing gives it.",
            };
            var command = WithRemoteCapableSession(new Command(
                "notice-names",
                "Name the backup's files a notice left out (FR-WOR-007): a notice counts what it found, and the "
                + "names need the set's passphrase, read from --passphrase-env."));
            command.Arguments.Add(noticeArgument);
            command.Options.Add(directOption);

            command.SetAction((parse, cancellationToken) => GuardAsync(() => ReadThroughGatewayAsync(
                parse,
                (gateway, token) => gateway.NoticeNamesAsync(parse.GetValue(noticeArgument)!, token),
                cancellationToken)));
        }

        // ------------------------------------------------------------ retention

        {
            var applyOption = new Option<bool>("--apply")
            {
                Description = "Tombstone, sweep and trim — the destructive half. Without it the pass reports only (FR-GC-005). "
                    + "Against a running service it needs --passphrase-env: the service cannot delete on its own, so "
                    + "each set's reclaim grant is derived here from the passphrase (ADR-0055).",
            };
            var command = WithRemoteCapableSession(new Command(
                "retention",
                "Run a retention pass per configured set (architecture 07): the report always, deletion only with --apply."));
            command.Options.Add(applyOption);
            command.Options.Add(directOption);

            command.SetAction((parse, cancellationToken) => GuardAsync(() => ReadThroughGatewayAsync(
                parse,
                (gateway, token) => gateway.RetentionAsync(parse.GetValue(applyOption), token),
                cancellationToken)));
        }

        // ----------------------------------------------------- delete-snapshots

        {
            var setOption = new Option<string>("--set")
            {
                Description = "The backup set the snapshots belong to, by name or id.",
                Required = true,
            };
            var snapshotsArgument = new Argument<string[]>("snapshot")
            {
                Description = "The snapshots to delete, as the hex ids `snapshots` lists.",
                Arity = ArgumentArity.OneOrMore,
            };
            var applyOption = new Option<bool>("--apply")
            {
                Description = "Delete them. Without it, say what would go and where each is held. Against a running "
                    + "service it needs --passphrase-env: the service cannot delete on its own, so the set's reclaim "
                    + "grant is derived here from the passphrase (ADR-0055).",
            };
            var command = WithRemoteCapableSession(new Command(
                "delete-snapshots",
                "Delete snapshots from this machine and every copy (ADR-0080): the set's other snapshots, and anything "
                + "they still need, stay. A set keeps at least one complete snapshot."));
            command.Options.Add(setOption);
            command.Options.Add(applyOption);
            command.Options.Add(directOption);
            command.Arguments.Add(snapshotsArgument);

            command.SetAction((parse, cancellationToken) => GuardAsync(() => ReadThroughGatewayAsync(
                parse,
                (gateway, token) => gateway.DeleteSnapshotsAsync(
                    parse.GetValue(setOption)!, parse.GetValue(snapshotsArgument) ?? [], parse.GetValue(applyOption), token),
                cancellationToken)));
        }

        // ------------------------------------------------------- config-export

        {
            var command = WithSession(new Command(
                "config-export", "Print the client configuration — schema-versioned and secret-free by construction."));

            command.SetAction((parse, cancellationToken) => GuardAsync(async () =>
            {
                using var session = await OpenSessionAsync(parse, cancellationToken).ConfigureAwait(false);
                output.WriteLine(ClientConfiguration.Load(session.ConfigurationPath).ExportJson());
                return 0;
            }));
        }

        // ---------------------------------------------------------------- pair



        // Opens a connection for a session verb. Unlike every other CLI path
        // this has no direct-mode fallback and should not: a session is minted
        // by a running service and means nothing without one, so "no service"
        // is the answer rather than a reason to do the work here instead.
        static async Task<IFallbackPlanClient> ConnectForSessionAsync(
            string stateDirectory, CancellationToken cancellationToken)
        {
            try
            {
                return await LocalServiceClient
                    .ConnectAsync(stateDirectory, "fallbackplan-cli", cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (ServiceConnectionException unreachable)
            {
                throw new CliFailureException(
                    Strings.FormatCliApplication_SessionsHeldRunningService(unreachable.Message),
                    unreachable);
            }
        }
        // `login` and `logout` — who is acting, rather than which process may
        // connect (ADR-0045 §1). Neither opens a repository: the service holds
        // the accounts, and this end holds only the token it is handed back.
        {
            var loginStateOption = new Option<string>("--state")
            {
                Description = "The service's state directory — where its local socket and this session live.",
                Required = true,
            };
            var userOption = new Option<string>("--user")
            {
                Description = "The account name.",
                Required = true,
            };
            var passwordVariableOption = new Option<string>("--password-env")
            {
                Description =
                    "The environment variable holding the password. A password is named by variable and "
                    + "never given on a command line, where it would reach the shell history and every "
                    + "process listing on the machine (FR-USR-006).",
                Required = true,
            };

            var login = new Command(
                "login",
                "Sign in to a running service and cache the session, so later commands need no password.");
            login.Options.Add(loginStateOption);
            login.Options.Add(userOption);
            login.Options.Add(passwordVariableOption);
            root.Subcommands.Add(login);

            login.SetAction((parse, cancellationToken) => GuardAsync(async () =>
            {
                var state = parse.GetValue(loginStateOption)!;
                var user = parse.GetValue(userOption)!;
                var variable = parse.GetValue(passwordVariableOption)!;

                if (Environment.GetEnvironmentVariable(variable) is not { Length: > 0 } password)
                {
                    throw new CliFailureException(
                        Strings.FormatCliApplication_EnvironmentVariableNotSet(variable));
                }

                var client = await ConnectForSessionAsync(state, cancellationToken).ConfigureAwait(false);
                await using (client.ConfigureAwait(false))
                {
                    var answered = await client
                        .ExecuteAsync(new LoginCommand(user, password), cancellationToken)
                        .ConfigureAwait(false);

                    switch (answered)
                    {
                        case SessionResult session:
                            new SessionCache(state).Save(session);
                            output.WriteLine(Strings.FormatCliApplication_SignedIn(session.User, session.Role.ToLowerInvariant()));
                            return 0;

                        case ServiceError refusal:
                            throw new CliFailureException(refusal.Message);

                        default:
                            throw new CliFailureException(
                                Strings.FormatCliApplication_ServiceAnswered(answered.GetType().Name));
                    }
                }
            }));

            var logoutState = new Option<string>("--state")
            {
                Description = "The service's state directory.",
                Required = true,
            };
            var logout = new Command("logout", "End this session at the service and forget it here.");
            logout.Options.Add(logoutState);
            root.Subcommands.Add(logout);

            logout.SetAction((parse, cancellationToken) => GuardAsync(async () =>
            {
                var state = parse.GetValue(logoutState)!;
                var cache = new SessionCache(state);
                var who = cache.User;

                // The local cache is cleared whatever the service says. A
                // service that is down cannot revoke, and leaving a token here
                // that the operator believes they have signed out of is the
                // worse of the two failures — the session dies with that
                // process anyway (ADR-0045 §5).
                try
                {
                    var client = await ConnectForSessionAsync(state, cancellationToken).ConfigureAwait(false);
                    await using (client.ConfigureAwait(false))
                    {
                        await cache.PresentAsync(client, cancellationToken).ConfigureAwait(false);
                        await client.ExecuteAsync(new LogoutCommand(), cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (CliFailureException)
                {
                    error.WriteLine(Strings.CliApplication_LogoutUnreached);
                }

                cache.Clear();
                output.WriteLine(who is null ? Strings.CliApplication_SignedOut : Strings.FormatCliApplication_SignedOutWho(who));
                return 0;
            }));

            // `restart` — the Owner's in-place recycle of the running service
            // (ADR-0049; contract 1.21). No direct-mode equivalent for the
            // same reason as `logs`: only a running service can restart.
            var restartState = new Option<string>("--state")
            {
                Description = "The service's state directory.",
                Required = true,
            };
            var restart = new Command(
                "restart",
                "Ask the running service to restart in place. Owner-only, and the restart signs every "
                + "session out — this one included.");
            restart.Options.Add(restartState);
            root.Subcommands.Add(restart);

            restart.SetAction((parse, cancellationToken) => GuardAsync(async () =>
            {
                var state = parse.GetValue(restartState)!;
                var cache = new SessionCache(state);
                var client = await ConnectForSessionAsync(state, cancellationToken).ConfigureAwait(false);
                await using (client.ConfigureAwait(false))
                {
                    await cache.PresentAsync(client, cancellationToken).ConfigureAwait(false);
                    switch (await client
                        .ExecuteAsync(new RestartServiceCommand(), cancellationToken).ConfigureAwait(false))
                    {
                        case AcknowledgedResult:
                            // The session dies with the old runtime by design
                            // (FR-USR-003); forgetting it here saves the next
                            // verb a refusal.
                            cache.Clear();
                            output.WriteLine(Strings.CliApplication_RestartCommanded);
                            return 0;

                        case ServiceError refusal:
                            throw new CliFailureException(refusal.Message);

                        case var answered:
                            throw new CliFailureException(
                                Strings.FormatCliApplication_ServiceAnswered(answered.GetType().Name));
                    }
                }
            }));
        }

        // ------------------------------------------------------------ settings

        {
            // The installation's own settings through the service (contract
            // 1.44, ADR-0037 Amendment 1). Service-only, like `restart`: they
            // are the service's settings, and only a running service can say
            // what width its pool runs at.
            var settingsState = new Option<string?>("--state")
            {
                Description = "The service's state directory; the machine-wide installation when absent.",
            };
            var windowOption = new Option<string?>("--window")
            {
                Description = "The hours background work may start in, HH:mm-HH:mm local time. An empty value "
                    + "removes the window.",
            };
            var readLimitOption = new Option<string?>("--read-limit")
            {
                Description = "The rate background captures read their sources at, e.g. \"40 MiB/s\". An empty "
                    + "value removes the limit.",
            };
            var maxBackupsOption = new Option<int?>("--max-backups")
            {
                Description = "The backup pool's width, 1 to 5; 0 returns it to the default. The pool is sized "
                    + "when the service starts, so a change applies at the next restart.",
            };
            var cpuLimitOption = new Option<string?>("--cpu-limit")
            {
                Description = "The share of this machine's processors background work is held to, a whole "
                    + "percentage of all of them together, e.g. \"25%\". An empty value removes the limit.",
            };
            var roomOption = new Option<string?>("--write-behind-room")
            {
                Description = "How much a run beside a peer alone may keep under the state directory for its stores, "
                    + "a whole number and a binary unit, e.g. \"256 MiB\". \"0 B\" keeps none; an empty value "
                    + "returns it to 1 GiB.",
            };
            var settings = new Command(
                "settings",
                "Show the service's installation settings — the background window, the background read limit, "
                + "the background CPU limit, the backup pool's width and the write-behind room — or change them.");
            settings.Options.Add(settingsState);
            settings.Options.Add(windowOption);
            settings.Options.Add(readLimitOption);
            settings.Options.Add(maxBackupsOption);
            settings.Options.Add(cpuLimitOption);
            settings.Options.Add(roomOption);
            root.Subcommands.Add(settings);

            settings.SetAction((parse, cancellationToken) => GuardAsync(async () =>
            {
                var state = parse.GetValue(settingsState);
                var window = parse.GetValue(windowOption);
                var readLimit = parse.GetValue(readLimitOption);
                var maxBackups = parse.GetValue(maxBackupsOption);
                var cpuLimit = parse.GetValue(cpuLimitOption);
                var room = parse.GetValue(roomOption);

                if (window is null && readLimit is null && maxBackups is null && cpuLimit is null && room is null)
                {
                    var current = await QueryLocalServiceAsync<ServiceSettingsResult>(
                        state, new GetServiceSettingsCommand(), cancellationToken).ConfigureAwait(false);
                    output.WriteLine(current.BackgroundWindow is { } openWindow
                        ? Strings.FormatCliApplication_SettingsBackgroundWindow(openWindow)
                        : Strings.CliApplication_SettingsBackgroundWindowNone);
                    output.WriteLine(current.BackgroundReadLimit is { } reads
                        ? Strings.FormatCliApplication_SettingsBackgroundReadLimit(reads)
                        : Strings.CliApplication_SettingsBackgroundReadLimitNone);
                    output.WriteLine(current.BackgroundCpuLimit is { } share
                        ? Strings.FormatCliApplication_SettingsBackgroundCpuLimit(share)
                        : Strings.CliApplication_SettingsBackgroundCpuLimitNone);
                    output.WriteLine(PoolWidth(current));
                    output.WriteLine(current.WriteBehindRoom is { } writeBehind
                        ? Strings.FormatCliApplication_SettingsWriteBehindRoom(writeBehind)
                        : Strings.CliApplication_SettingsWriteBehindRoomDefault);
                    return 0;
                }

                var change = await QueryLocalServiceAsync<ConfigurationChangeResult>(
                    state, new UpdateServiceSettingsCommand(window, readLimit, maxBackups, cpuLimit, room), cancellationToken)
                    .ConfigureAwait(false);
                foreach (var line in change.Lines)
                {
                    output.WriteLine(line);
                }

                return 0;
            }));

            // A width saved but not yet running is said as such: the pool is
            // sized when the service starts.
            static string PoolWidth(ServiceSettingsResult settings)
            {
                var stored = OperationGateway.Count(settings.MaxConcurrentBackups ?? 2);
                var running = OperationGateway.Count(settings.EffectiveMaxConcurrentBackups);
                var runsAsStored = (settings.MaxConcurrentBackups ?? 2) == settings.EffectiveMaxConcurrentBackups;
                return (settings.MaxConcurrentBackups is null, runsAsStored) switch
                {
                    (true, true) => Strings.FormatCliApplication_SettingsPoolDefault(stored),
                    (false, true) => Strings.FormatCliApplication_SettingsPool(stored),
                    (true, false) => Strings.FormatCliApplication_SettingsPoolDefaultUntilRestart(stored, running),
                    (false, false) => Strings.FormatCliApplication_SettingsPoolUntilRestart(stored, running),
                };
            }
        }

        {
            // A destination's settings through the service (contract 1.44,
            // and 1.94 for the proof share). The declaration is read back
            // first and sent whole, so an edit of these carries everything
            // else it says unchanged.
            var destinationName = new Argument<string>("name")
            {
                Description = "The destination, by the name its declaration gives it.",
            };
            var destinationState = new Option<string?>("--state")
            {
                Description = "The service's state directory; the machine-wide installation when absent.",
            };
            var transferLimitOption = new Option<string?>("--transfer-limit")
            {
                Description = "The rate background work may move bytes to or from it at, e.g. \"2 MiB/s\". An "
                    + "empty value removes the limit.",
            };
            var drillDaysOption = new Option<int?>("--drill-days")
            {
                Description = "How often a restore drill reads from it, in days; 0 removes the cadence, which "
                    + "means the default for a local path and never for a peer, a bucket or a container.",
            };
            var proofShareOption = new Option<int?>("--proof-share")
            {
                Description = "The most of a new backup's blobs one pass proves there; 0 returns it to the default of "
                    + $"{DestinationConfiguration.DefaultNewBackupProofShare}.",
            };
            var rotationSampleOption = new Option<int?>("--rotation-sample")
            {
                Description = "How many keys a pass's rotating sample asks about there; 0 returns it to the default "
                    + $"of {DestinationConfiguration.DefaultRotationSample}.",
            };
            var offlineDaysOption = new Option<int?>("--offline-warning-days")
            {
                Description = "How many days it may go unanswered before it is warned of; 0 returns it to the default "
                    + $"of {DestinationConfiguration.DefaultOfflineWarningDays}.",
            };
            var destinationSettings = new Command(
                "destination-settings",
                "Show a destination's transfer limit, drill cadence, proof share, rotating sample and offline warning, "
                    + "or change them.");
            destinationSettings.Arguments.Add(destinationName);
            destinationSettings.Options.Add(destinationState);
            destinationSettings.Options.Add(transferLimitOption);
            destinationSettings.Options.Add(drillDaysOption);
            destinationSettings.Options.Add(proofShareOption);
            destinationSettings.Options.Add(rotationSampleOption);
            destinationSettings.Options.Add(offlineDaysOption);
            root.Subcommands.Add(destinationSettings);

            destinationSettings.SetAction((parse, cancellationToken) => GuardAsync(async () =>
            {
                var name = parse.GetValue(destinationName)!;
                var state = parse.GetValue(destinationState);
                var transferLimit = parse.GetValue(transferLimitOption);
                var drillDays = parse.GetValue(drillDaysOption);
                var proofShare = parse.GetValue(proofShareOption);
                var rotationSample = parse.GetValue(rotationSampleOption);
                var offlineDays = parse.GetValue(offlineDaysOption);

                var listed = await QueryLocalServiceAsync<DestinationsResult>(
                    state, new ListDestinationsCommand(), cancellationToken).ConfigureAwait(false);
                var destination = listed.Destinations.FirstOrDefault(candidate =>
                        string.Equals(candidate.Name, name, StringComparison.Ordinal))
                    ?? throw new CliFailureException(Strings.FormatCliApplication_NoDestinationNamedDeclared(name));

                if (transferLimit is null && drillDays is null && proofShare is null && rotationSample is null
                    && offlineDays is null)
                {
                    output.WriteLine(destination.TransferLimit is { } limit
                        ? Strings.FormatCliApplication_SettingsTransferLimit(limit)
                        : Strings.CliApplication_SettingsTransferLimitNone);
                    // The scheduler's rule (ADR-0054 Amendment 3, ADR-0091,
                    // ADR-0093): only a local path has a default.
                    output.WriteLine(destination.DrillIntervalDays switch
                    {
                        1 => Strings.CliApplication_SettingsDrillEveryDay,
                        { } days => Strings.FormatCliApplication_SettingsDrillEveryDays(OperationGateway.Count(days)),
                        null when destination.Kind == "local-path" => Strings.CliApplication_SettingsDrillDefault,
                        null => Strings.FormatCliApplication_SettingsDrillNever(destination.Kind),
                    });
                    output.WriteLine(destination.NewBackupProofShare is { } share
                        ? Strings.FormatCliApplication_SettingsProofShare(OperationGateway.Count(share))
                        : Strings.FormatCliApplication_SettingsProofShareDefault(
                            OperationGateway.Count(DestinationConfiguration.DefaultNewBackupProofShare)));
                    output.WriteLine(destination.RotationSample is { } sample
                        ? Strings.FormatCliApplication_SettingsRotationSample(OperationGateway.Count(sample))
                        : Strings.FormatCliApplication_SettingsRotationSampleDefault(
                            OperationGateway.Count(DestinationConfiguration.DefaultRotationSample)));
                    // The default is a week, so it is never one day.
                    output.WriteLine(destination.OfflineWarningDays switch
                    {
                        1 => Strings.CliApplication_SettingsOfflineWarningDay,
                        { } away => Strings.FormatCliApplication_SettingsOfflineWarningDays(OperationGateway.Count(away)),
                        null => Strings.FormatCliApplication_SettingsOfflineWarningDefault(
                            OperationGateway.Count(DestinationConfiguration.DefaultOfflineWarningDays)),
                    });
                    return 0;
                }

                var answer = await QueryLocalServiceAsync<ServiceResult>(
                    state,
                    new UpsertDestinationCommand(destination with
                    {
                        TransferLimit = transferLimit,
                        DrillIntervalDays = drillDays,
                        NewBackupProofShare = proofShare,
                        RotationSample = rotationSample,
                        OfflineWarningDays = offlineDays,
                    }),
                    cancellationToken).ConfigureAwait(false);
                if (answer is ConfigurationChangeResult change)
                {
                    foreach (var line in change.Lines)
                    {
                        output.WriteLine(line);
                    }
                }

                output.WriteLine($"destination '{name}' saved.");
                return 0;
            }));
        }

        {
            // The credential an object-store destination's requests are
            // authorised by (contract 1.60, ADR-0091; contract 1.61,
            // ADR-0093): an s3 destination's access key, or an azure-blob
            // destination's account key or shared access signature. The
            // secret is read from a named environment variable, never an
            // argument a process listing or a shell history keeps, and leaves
            // this process only sealed to the service's recipient key for this
            // destination, under the purpose of its kind (NFR-SEC-009).
            var storeName = new Argument<string>("name")
            {
                Description = "The s3 or azure-blob destination, by the name its declaration gives it.",
            };
            var storeState = new Option<string?>("--state")
            {
                Description = "The service's state directory; the machine-wide installation when absent.",
            };
            var accessKeyIdOption = new Option<string?>("--access-key-id")
            {
                Description = "With --secret-env: the access key id the store knows the key by.",
            };
            var secretEnvOption = new Option<string?>("--secret-env")
            {
                Description = "For an s3 destination: the environment variable holding the secret access key. Read "
                    + "here, sealed to the service, and never printed.",
            };
            var accountKeyEnvOption = new Option<string?>("--account-key-env")
            {
                Description = "For an azure-blob destination: the environment variable holding the storage "
                    + "account's key. Read here, sealed to the service, and never printed.",
            };
            var signatureEnvOption = new Option<string?>("--sas-env")
            {
                Description = "For an azure-blob destination: the environment variable holding a shared access "
                    + "signature for its container. Read here, sealed to the service, and never printed.",
            };
            var destinationCredentials = new Command(
                "destination-credentials",
                "Store the credential an s3 or azure-blob destination's requests are authorised by.");
            destinationCredentials.Arguments.Add(storeName);
            destinationCredentials.Options.Add(storeState);
            destinationCredentials.Options.Add(accessKeyIdOption);
            destinationCredentials.Options.Add(secretEnvOption);
            destinationCredentials.Options.Add(accountKeyEnvOption);
            destinationCredentials.Options.Add(signatureEnvOption);
            root.Subcommands.Add(destinationCredentials);

            destinationCredentials.SetAction((parse, cancellationToken) => GuardAsync(async () =>
            {
                var name = parse.GetValue(storeName)!;
                var state = parse.GetValue(storeState);
                var accessKeyId = parse.GetValue(accessKeyIdOption);
                (string Option, string? Variable, string? Kind)[] secrets =
                [
                    ("--secret-env", parse.GetValue(secretEnvOption), null),
                    ("--account-key-env", parse.GetValue(accountKeyEnvOption), "shared-key"),
                    ("--sas-env", parse.GetValue(signatureEnvOption), "sas"),
                ];

                // One secret per call, named by the option that says what it
                // is: the kind decides the envelope's purpose, so it is never
                // guessed from the secret's shape.
                var named = secrets.Where(secret => secret.Variable is not null).ToList();
                if (named.Count != 1)
                {
                    throw new CliFailureException(named.Count == 0
                        ? Strings.CliApplication_NameSecretStoreSecret
                        : Strings.FormatCliApplication_OneSecretPerCall(
                            string.Join(", ", named.Select(secret => secret.Option))));
                }

                var (_, variable, kind) = named[0];
                if (kind is null && string.IsNullOrWhiteSpace(accessKeyId))
                {
                    throw new CliFailureException(Strings.CliApplication_SecretEnvNeedsAccess);
                }

                if (kind is not null && accessKeyId is not null)
                {
                    var beside = kind == "shared-key"
                        ? Strings.CliApplication_AccessKeyIdBesideAccountKey
                        : Strings.CliApplication_AccessKeyIdBesideSignature;
                    throw new CliFailureException(beside);
                }

                if (Environment.GetEnvironmentVariable(variable!) is not { Length: > 0 } secret)
                {
                    var unset = kind switch
                    {
                        null => Strings.FormatCliApplication_SecretAccessKeyUnset(variable),
                        "shared-key" => Strings.FormatCliApplication_AccountKeyUnset(variable),
                        _ => Strings.FormatCliApplication_SignatureUnset(variable),
                    };
                    throw new CliFailureException(unset);
                }

                var description = await QueryLocalServiceAsync<ServiceDescriptionResult>(
                    state, new DescribeServiceCommand(), cancellationToken).ConfigureAwait(false);
                if (description.RestoreGrantRecipient is not { Length: > 0 } recipientHex)
                {
                    throw new CliFailureException(
                        Strings.CliApplication_ServiceDoesNotPublish);
                }

                string envelope;
                try
                {
                    var recipient = Convert.FromHexString(recipientHex);
                    envelope = Convert.ToHexStringLower(kind switch
                    {
                        null => WriteOnlyProvisioning.SealAccessKeySecret(recipient, name, accessKeyId!, secret),
                        "shared-key" => WriteOnlyProvisioning.SealAccountKey(recipient, name, secret),
                        _ => WriteOnlyProvisioning.SealSharedAccessSignature(recipient, name, secret),
                    });
                }
                catch (ArgumentException malformed)
                {
                    throw new CliFailureException(malformed.Message);
                }

                // An access key crosses naming no kind, as it did before 1.61,
                // so a service that predates the other two still takes it.
                var stored = await QueryLocalServiceAsync<ConfigurationChangeResult>(
                    state, new SetDestinationCredentialsCommand(name, accessKeyId, envelope, kind), cancellationToken)
                    .ConfigureAwait(false);
                foreach (var line in stored.Lines)
                {
                    output.WriteLine(line);
                }

                return 0;
            }));
        }
        {
            // Not a session verb: pairing needs no repository or passphrase,
            // only the console's own state directory to hold its identity and
            // the grant it is about to pin (ADR-0030 §1).
            var connectArgument = new Argument<string>("host:port")
            {
                Description = "The service's remote binding, as host:port.",
            };
            var stateArgOption = new Option<string>("--state")
            {
                Description = "The console's state directory (its peer identity and pairings).",
                Required = true,
            };
            var labelOption = new Option<string?>("--label")
            {
                Description = "A human label for this service, for display only.",
            };
            var roleOption = new Option<string?>("--role")
            {
                Description = "The role this console records for the service: stores-here, stores-for-us (default), "
                    + "or both. Declared on the wire and approved by both humans (ADR-0030 Amendment 2).",
            };

            var command = new Command("pair", "Pair this console with a service's remote binding (ADR-0030).");
            command.Arguments.Add(connectArgument);
            command.Options.Add(stateArgOption);
            command.Options.Add(labelOption);
            command.Options.Add(roleOption);
            root.Subcommands.Add(command);

            command.SetAction((parse, cancellationToken) => GuardAsync(async () =>
            {
                var target = parse.GetValue(connectArgument)!;
                if (!TryParseEndpoint(target, out var host, out var port))
                {
                    throw new CliFailureException(Strings.FormatCliApplication_NotHostPort(target));
                }

                var state = parse.GetValue(stateArgOption)!;
                var label = parse.GetValue(labelOption);
                if (!PeerRoles.TryParse(parse.GetValue(roleOption), out var role))
                {
                    throw new CliFailureException(
                        Strings.FormatCliApplication_RoleNotStoresStores(parse.GetValue(roleOption)));
                }

                using var keypair = PeerKeypairStore.Open(state);
                var grants = PeerGrantStore.Open(state);

                output.WriteLine(Strings.FormatCliApplication_ThisConsoleIsPeer(keypair.Identity.Fingerprint));
                output.WriteLine(Strings.FormatCliApplication_Dialling(host, OperationGateway.Count(port)));

                await using var connection = await PeerTlsConnection.DialAsync(
                    host, port, DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);

                var result = await PairingCeremony.OfferAsync(
                    connection.Stream, keypair, grants, label ?? Environment.MachineName, role,
                    (prospect, _) =>
                    {
                        output.WriteLine(Strings.FormatCliApplication_PairingWith(prospect.PeerLabel, prospect.PeerIdentity.Fingerprint));
                        output.WriteLine(Strings.FormatCliApplication_TheyWillRecord(DescribeRole(prospect.TheirRoleForUs)));
                        output.WriteLine(Strings.FormatCliApplication_PairingCompareString(prospect.ShortAuthenticationString));
                        output.Write(Strings.CliApplication_PairingApprovePrompt);
                        output.Flush();
                        var answer = Console.In.ReadLine();
                        return ValueTask.FromResult(answer is not null && answer.Trim().StartsWith('y'));
                    },
                    (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), cancellationToken).ConfigureAwait(false);

                if (result.Approved)
                {
                    output.WriteLine(Strings.FormatCliApplication_PairedWith(result.Grant!.Label, result.Grant.Identity.Fingerprint));
                    return 0;
                }

                // The refusal is the declining side's own sentence, quoted
                // as it came rather than punctuated again.
                output.WriteLine(result.Refusal is { } refusal
                    ? Strings.FormatCliApplication_PairingDidNotComplete(refusal.Text)
                    : Strings.CliApplication_PairingPeerWentAway);
                return 1;
            }));
        }

        // ---------------------------------------------------------------- claim
        {
            // The morning the machine is gone
            // ([ADR-0053](../../docs/adr/0053-peer-claim-and-configuration-recovery.md)).
            // A protocol verb like `pair`, not a gateway verb: the claimant
            // has no service, no configuration and no repository — the one
            // thing it has is the passphrase, and everything here is derived
            // from that and what the peer serves.
            var connectArgument = new Argument<string>("host:port")
            {
                Description = "The peer holding the replica, as host:port.",
            };
            var stateArgOption = new Option<string>("--state")
            {
                Description = "This machine's state directory (its peer identity and the pairing with the peer).",
                Required = true,
            };
            var claimFingerprintOption = new Option<string?>("--fingerprint")
            {
                Description = "Fingerprint of the pinned peer to expect. Omit it when exactly one peer is pinned "
                    + "to store for this machine.",
            };

            var command = new Command(
                "claim",
                "Prove a peer's replica is this installation's — with the passphrase and nothing else — and have "
                + "the attribution follow this machine (ADR-0053). Pair with the peer first.");
            command.Arguments.Add(connectArgument);
            command.Options.Add(stateArgOption);
            command.Options.Add(passphraseEnvOption);
            command.Options.Add(claimFingerprintOption);
            root.Subcommands.Add(command);

            command.SetAction((parse, cancellationToken) => GuardAsync(async () =>
            {
                var target = parse.GetValue(connectArgument)!;
                if (!TryParseEndpoint(target, out var host, out var port))
                {
                    throw new CliFailureException(Strings.FormatCliApplication_NotHostPort(target));
                }

                var state = parse.GetValue(stateArgOption)!;
                using var keypair = PeerKeypairStore.Open(state);
                var grants = PeerGrantStore.Open(state);
                var expected = ResolveClaimPeer(grants, parse.GetValue(claimFingerprintOption));
                using var passphrase = CliSession.ReadPassphrase(PassphraseEnv(parse));

                await using var connection = await PeerTlsConnection.DialAsync(
                    host, port, DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);
                var session = await PeerSessionDriver.DialAsync(
                    connection, keypair, grants, expected, "fallbackplan-cli",
                    terms: null, requiredFeatures: null, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);

                // Phase one: ask which derivations to run. The salt lives in
                // the replica, behind the attribution gate, so the peer is
                // the only party that can say — and it says only salts and
                // public parameters, never which is whose.
                await PeerFrame.WriteAsync(session.Stream, new ReplicationClaimOpen(), cancellationToken)
                    .ConfigureAwait(false);
                var parameters = await ReadClaimAnswerAsync(
                    session.Stream, PeerMessageType.ReplicationClaimParameters, ReplicationClaimParameters.Read,
                    cancellationToken).ConfigureAwait(false);

                if (parameters.Salts.Count == 0)
                {
                    throw new CliFailureException(
                        Strings.CliApplication_PeerHoldsNoReplica);
                }

                // Phase two: one claim per served derivation. Argon2id runs
                // here, after the dial, because the inputs came over it; the
                // claimant cannot tell which salt is its own, and every seed
                // is zeroed as soon as it has signed.
                var signed = ReplicationClaim.EncodeForSigning(session.Binding.Span, keypair.Identity.Fingerprint);
                var keys = new List<ReadOnlyMemory<byte>>(parameters.Salts.Count);
                var signatures = new List<ReadOnlyMemory<byte>>(parameters.Salts.Count);
                for (var index = 0; index < parameters.Salts.Count; index++)
                {
                    using var authority = WriteOnlyDerivation.Derive(
                        passphrase,
                        new Domain.Configuration.Argon2Parameters
                        {
                            MemoryKiB = parameters.MemoryKiB[index],
                            Iterations = parameters.Iterations[index],
                            Parallelism = parameters.Parallelism[index],
                        },
                        parameters.Salts[index].Span,
                        Domain.Configuration.KdfValidationMode.OpenRepository);
                    var seed = authority.ClaimKeySeed.ToArray();
                    try
                    {
                        using var signer = RepositorySigner.FromSeed(seed, KeyGeneration.Zero);
                        keys.Add(signer.PublicKey.ToArray());
                        signatures.Add(signer.Sign(signed));
                    }
                    finally
                    {
                        System.Security.Cryptography.CryptographicOperations.ZeroMemory(seed);
                    }
                }

                await PeerFrame.WriteAsync(session.Stream, new ReplicationClaim(keys, signatures), cancellationToken)
                    .ConfigureAwait(false);
                var accepted = await ReadClaimAnswerAsync(
                    session.Stream, PeerMessageType.ReplicationClaimAccepted, ReplicationClaimAccepted.Read,
                    cancellationToken).ConfigureAwait(false);

                if (accepted.RepositoryIds.Count == 0)
                {
                    output.WriteLine(Strings.CliApplication_ClaimNamedNoReplica);
                    return 1;
                }

                output.WriteLine(Strings.FormatCliApplication_ClaimedReplicas(
                    OperationGateway.Count(accepted.RepositoryIds.Count), host, OperationGateway.Count(port), keypair.Identity.Fingerprint));
                foreach (var id in accepted.RepositoryIds)
                {
                    output.WriteLine($"  {Convert.ToHexStringLower(id.Span)}");
                }

                return 0;

                static async Task<T> ReadClaimAnswerAsync<T>(
                    Stream stream, PeerMessageType expected, Func<System.Formats.Cbor.CborReader, T> read,
                    CancellationToken cancellationToken)
                {
                    var answer = await PeerFrame.ReadAsync(stream, cancellationToken).ConfigureAwait(false)
                        ?? throw new CliFailureException(Strings.CliApplication_PeerClosedConnectionWithout);

                    if (answer.Type == PeerMessageType.SessionRefuse)
                    {
                        // The refusal is the whole diagnosis, and it is the
                        // peer's words rather than ours: "no replica here is
                        // claimable under that key" — which is also what a
                        // wrong passphrase reads as, since nothing on this
                        // machine can tell the two apart — or that this
                        // destination is too old to offer the ceremony.
                        throw new CliFailureException(
                            Strings.FormatCliApplication_PeerRefusedClaim(SessionRefuse.Read(answer.Body).Text));
                    }

                    if (answer.Type != expected)
                    {
                        throw new CliFailureException(Strings.FormatCliApplication_PeerAnsweredClaim(answer.Type));
                    }

                    return read(answer.Body);
                }
            }));
        }

        // ------------------------------------------------- discover and adopt

        // Adopting a destination's archives after a rebuild (ADR-0061): both
        // verbs are the service's to do — discovery reads the destination's
        // descriptors, adoption writes the service's own state — so each
        // speaks to the running service, locally or over --connect, and
        // never touches a repository in this process.
        async Task<int> WithServiceClientAsync(
            ParseResult parse, Func<IFallbackPlanClient, Task<int>> work, CancellationToken cancellationToken)
        {
            if (ResolveRemote(parse, direct: false) is { } target)
            {
                await using var connection = await RemotePeer.ConnectAsync(
                    target.Host, target.Port, target.State, target.Fingerprint, "fallbackplan-cli", cancellationToken)
                    .ConfigureAwait(false);
                error.WriteLine(Strings.FormatOperationGateway_ModeRemote(target.Host, target.Port));
                return await work(connection.Client).ConfigureAwait(false);
            }

            var state = parse.GetValue(stateOption) is { Length: > 0 } named ? named : InstallationDefaults.StateDirectory;
            LocalServiceClient client;
            try
            {
                client = await LocalServiceClient.ConnectAsync(state, "fallbackplan-cli", cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (ServiceConnectionException)
            {
                throw new CliFailureException(
                    Strings.FormatCliApplication_NoServiceListeningStartOne(state));
            }

            await using (client.ConfigureAwait(false))
            {
                await new SessionCache(state).PresentAsync(client, cancellationToken).ConfigureAwait(false);
                error.WriteLine(Strings.FormatCliApplication_ModeServiceAnswered(state));
                return await work(client).ConfigureAwait(false);
            }
        }

        static async Task<TResult> AskAsync<TResult>(
            IFallbackPlanClient client, ServiceCommand command, CancellationToken cancellationToken)
            where TResult : ServiceResult
        {
            var result = await client.ExecuteAsync(command, cancellationToken).ConfigureAwait(false);
            return result switch
            {
                TResult expected => expected,
                ServiceError serviceError => throw new CliFailureException(serviceError.Message),
                _ => throw new CliFailureException(Strings.FormatCliApplication_ServiceAnswered(result.GetType().Name)),
            };
        }

        {
            var receiptsStateOption = new Option<string>("--state")
            {
                Description = "The state directory whose filed receipts to read.",
                Required = true,
            };
            var receiptsKindOption = new Option<string?>("--kind")
            {
                Description = "Only one kind of receipt: 'deletion' or 'replication'.",
            };
            var receiptsSetOption = new Option<string?>("--set")
            {
                Description = "Only receipts this installation filed as the commander of the named set.",
            };
            var receiptsRepositoryOption = new Option<string?>("--repository")
            {
                Description = "Only receipts for one repository, by its id (32 hex digits).",
            };
            var receiptsLimitOption = new Option<int?>("--limit")
            {
                Description = "At most this many of the newest; without it, every receipt on file is read.",
            };
            var receiptsJsonOption = new Option<bool>("--json")
            {
                Description = "Print the receipts as a JSON array instead of text.",
            };
            var command = new Command(
                "receipts",
                "Read back the receipts filed under a state directory — what peers attested deleting on this "
                + "installation's instruction and holding after its pushes, and what this installation attested "
                + "on theirs (ADR-0063, ADR-0064). Every fact shown is taken from the signed bytes, and each "
                + "receipt's signature is checked again as it is read.");
            command.Options.Add(receiptsStateOption);
            command.Options.Add(receiptsKindOption);
            command.Options.Add(receiptsSetOption);
            command.Options.Add(receiptsRepositoryOption);
            command.Options.Add(receiptsLimitOption);
            command.Options.Add(receiptsJsonOption);
            root.Subcommands.Add(command);

            command.SetAction((parse, _) => GuardAsync(() =>
            {
                var state = parse.GetValue(receiptsStateOption)!;
                if (!Directory.Exists(state))
                {
                    throw new CliFailureException(Strings.FormatCliApplication_NoStateDirectoryNothing(state));
                }

                var kind = parse.GetValue(receiptsKindOption);
                if (kind is not null && kind is not (DeletionReceiptStore.Kind or ReplicationReceiptStore.Kind))
                {
                    throw new CliFailureException(
                        Strings.FormatCliApplication_KindTakesNot(
                            DeletionReceiptStore.Kind, ReplicationReceiptStore.Kind, kind));
                }

                string? repositoryIdHex = null;
                if (parse.GetValue(receiptsRepositoryOption) is { } repository)
                {
                    if (!DeletionReceiptReport.TryParseRepositoryId(repository, out var parsed))
                    {
                        throw new CliFailureException(Strings.CliApplication_RepositoryIdNotHex);
                    }

                    repositoryIdHex = parsed;
                }

                var limit = parse.GetValue(receiptsLimitOption);
                if (limit is <= 0)
                {
                    throw new CliFailureException(Strings.CliApplication_LimitMustLeast);
                }

                // No limit reads everything, which is what an operator
                // reading their own audit trail asked for; a limit bounds the
                // reading and not only the printing.
                IReadOnlyList<FiledDeletionReceipt> deletions = kind == ReplicationReceiptStore.Kind
                    ? []
                    : DeletionReceiptStore.Open(state).List(repositoryIdHex, limit);
                IReadOnlyList<FiledReplicationReceipt> replications = kind == DeletionReceiptStore.Kind
                    ? []
                    : ReplicationReceiptStore.Open(state).List(repositoryIdHex, limit);
                if (parse.GetValue(receiptsSetOption) is { } set)
                {
                    deletions = [.. deletions.Where(filed => string.Equals(filed.Set, set, StringComparison.Ordinal))];
                    replications =
                        [.. replications.Where(filed => string.Equals(filed.Set, set, StringComparison.Ordinal))];
                }

                if (parse.GetValue(receiptsJsonOption))
                {
                    output.WriteLine(ReceiptReport.ToJson(deletions, replications));
                }
                else
                {
                    ReceiptReport.Write(output, deletions, replications, kind);
                }

                return Task.FromResult(0);
            }));
        }

        {
            var receiptsStateOption = new Option<string?>("--state")
            {
                Description = "The state directory whose kept restore receipts to read: the service's, or one direct mode used. "
                    + "With --connect, this console's own (its peer identity and pairings).",
                Required = true,
            };
            var receiptsRunOption = new Option<string?>("--run")
            {
                Description = "Print one run's receipt whole, as it was kept, by the run's sixteen hex digits. With --connect, "
                    + "the files it did not restore, through the passphrase --passphrase-env names.",
            };
            var receiptsLimitOption = new Option<int?>("--limit")
            {
                Description = "At most this many of the newest; with --connect and --run, of the files it did not restore.",
            };
            var receiptsListJsonOption = new Option<bool>("--json")
            {
                Description = "List the receipts as JSON, each as the service answers it, from the state directory or a "
                    + "paired service alike (ADR-0141). --run prints one receipt as JSON already, as it was kept.",
            };
            var receiptsForgetOption = new Option<bool>("--forget")
            {
                Description = "Let the receipt of the run --run names go: its file is removed from the state directory, "
                    + "and every other run's stays (ADR-0139). With --connect, the paired service lets its own go (ADR-0140).",
            };
            var receiptsForgetAllOption = new Option<bool>("--forget-all")
            {
                Description = "Let every run's receipt go at once (ADR-0161): each run's file is removed from the state "
                    + "directory, and nothing else kept there. With --connect, the paired service lets each it lists go.",
            };
            var receiptsOlderThanOption = new Option<int?>("--older-than-days")
            {
                Description = "With --forget-all, let go only the receipts of runs that ended more than this many days "
                    + "ago (ADR-0164). A receipt that does not say when its run ended stays, and is named.",
            };
            var command = new Command(
                "restore-receipts",
                "Read back the restore receipts kept under a state directory, by the service or in direct mode "
                + "(ADR-0124): each run, newest first, with when it ended, what became of its files and where it "
                + "wrote them, or one run's receipt whole. With --connect, those a paired service keeps (ADR-0128), "
                + "and one run's files it did not restore, through the passphrase. With --run and --forget, let that "
                + "run's receipt go, from the state directory or the paired service (ADR-0139, ADR-0140), and with "
                + "--forget-all every run's (ADR-0161), or with --older-than-days only those of runs that ended "
                + "longer ago (ADR-0164).");
            command.Options.Add(receiptsStateOption);
            command.Options.Add(receiptsRunOption);
            command.Options.Add(receiptsLimitOption);
            command.Options.Add(receiptsForgetOption);
            command.Options.Add(receiptsForgetAllOption);
            command.Options.Add(receiptsOlderThanOption);
            command.Options.Add(receiptsListJsonOption);
            command.Options.Add(connectOption);
            command.Options.Add(fingerprintOption);
            command.Options.Add(passphraseEnvOption);
            root.Subcommands.Add(command);

            command.SetAction((parse, cancellationToken) => GuardAsync(() =>
            {
                var run = parse.GetValue(receiptsRunOption);
                var limit = parse.GetValue(receiptsLimitOption);
                var forget = parse.GetValue(receiptsForgetOption);
                var forgetAll = parse.GetValue(receiptsForgetAllOption);
                var olderThanDays = parse.GetValue(receiptsOlderThanOption);
                if (forgetAll && (run is not null || forget))
                {
                    throw new CliFailureException(Strings.CliApplication_ForgetAllNamesNoRun);
                }

                if (olderThanDays is not null && !forgetAll)
                {
                    throw new CliFailureException(Strings.CliApplication_OlderThanDaysGoesWithForgetAll);
                }

                if (olderThanDays is <= 0)
                {
                    throw new CliFailureException(Strings.CliApplication_OlderThanDaysTakesAtLeastOne);
                }

                if (forget && run is null)
                {
                    throw new CliFailureException(Strings.CliApplication_ForgetNamesTheReceipt);
                }

                if (parse.GetValue(connectOption) is not null)
                {
                    // Refused before the service is dialled, as a state
                    // directory's reading refuses them before it is read.
                    if (run is not null)
                    {
                        RestoreReceiptReport.RefuseUnlessARun(run);
                    }

                    if (limit is <= 0)
                    {
                        throw new CliFailureException(Strings.CliApplication_LimitTakesAtLeastOne);
                    }

                    return WithServiceAsync(
                        parse,
                        client => forgetAll
                            ? RestoreReceiptReport.LetGoAllThroughServiceAsync(output, client, olderThanDays, cancellationToken)
                            : run is null
                            ? parse.GetValue(receiptsListJsonOption)
                                ? RestoreReceiptReport.WriteServiceKeptJsonAsync(output, client, limit, cancellationToken)
                                : RestoreReceiptReport.WriteServiceKeptAsync(output, client, limit, cancellationToken)
                            : forget
                                ? RestoreReceiptReport.LetGoThroughServiceAsync(output, client, run, cancellationToken)
                                : RestoreReceiptReport.WriteServiceRunAsync(
                                    output, client, parse.GetValue(passphraseEnvOption), run, limit, cancellationToken),
                        cancellationToken,
                        receiptsStateOption);
                }

                var state = parse.GetValue(receiptsStateOption)!;
                if (!Directory.Exists(state))
                {
                    throw new CliFailureException(Strings.FormatCliApplication_NoStateDirectoryKeepsReceipts(state));
                }

                if (forgetAll)
                {
                    RestoreReceiptReport.LetGoAll(output, state, olderThanDays);
                    return Task.FromResult(0);
                }

                if (run is not null)
                {
                    if (forget)
                    {
                        RestoreReceiptReport.LetGo(output, state, run);
                    }
                    else
                    {
                        RestoreReceiptReport.WriteRun(output, state, run);
                    }

                    return Task.FromResult(0);
                }

                if (limit is <= 0)
                {
                    throw new CliFailureException(Strings.CliApplication_LimitTakesAtLeastOne);
                }

                if (parse.GetValue(receiptsListJsonOption))
                {
                    RestoreReceiptReport.WriteKeptJson(output, state, limit);
                }
                else
                {
                    RestoreReceiptReport.WriteKept(output, state, limit);
                }

                return Task.FromResult(0);
            }));
        }

        {
            var partsStateOption = new Option<string>("--state")
            {
                Description = "The state directory a restore in direct mode used.",
                Required = true,
            };
            var partsForgetOption = new Option<string?>("--forget")
            {
                Description = "Let the parts of the destination this names go, by the name the listing gives it: its folder "
                    + "is removed from the state directory, and every other destination's stays.",
            };
            var partsForgetAllOption = new Option<bool>("--forget-all")
            {
                Description = "Let every destination's parts go at once (ADR-0158): each folder is removed from the state "
                    + "directory but one a restore in direct mode is under way to, which keeps its parts.",
            };
            var partsOlderThanOption = new Option<int?>("--older-than-days")
            {
                Description = "With --forget-all, let go only the parts of destinations whose run began more than this "
                    + "many days ago (ADR-0165). One whose run did not say when it began stays, and is named.",
            };
            var command = new Command(
                "restore-parts",
                "List each destination a restore in direct mode left unfinished under a state directory (ADR-0142): what "
                + "its run restores and where, when it began, and what its parts keep of the backup's files. With --forget, "
                + "let one destination's parts go, and with --forget-all every one's, or with --older-than-days those whose "
                + "run began longer ago (ADR-0165). The service lists its own runs with restore-resume.");
            command.Options.Add(partsStateOption);
            command.Options.Add(partsForgetOption);
            command.Options.Add(partsForgetAllOption);
            command.Options.Add(partsOlderThanOption);
            root.Subcommands.Add(command);

            command.SetAction((parse, cancellationToken) => GuardAsync(() =>
            {
                var state = parse.GetValue(partsStateOption)!;
                if (!Directory.Exists(state))
                {
                    throw new CliFailureException(Strings.FormatCliApplication_NoStateDirectoryKeepsReceipts(state));
                }

                var forgetAll = parse.GetValue(partsForgetAllOption);
                var olderThanDays = parse.GetValue(partsOlderThanOption);
                if (olderThanDays is not null && !forgetAll)
                {
                    throw new CliFailureException(Strings.CliApplication_OlderThanDaysSaysWhichParts);
                }

                if (olderThanDays is <= 0)
                {
                    throw new CliFailureException(Strings.CliApplication_OlderThanDaysTakesAtLeastOne);
                }

                if (parse.GetValue(partsForgetOption) is { } name)
                {
                    if (forgetAll)
                    {
                        throw new CliFailureException(Strings.DirectRestorePartsReport_ForgetAndForgetAll);
                    }

                    DirectRestorePartsReport.LetGo(output, state, name);
                }
                else if (forgetAll)
                {
                    DirectRestorePartsReport.LetGoAll(output, state, olderThanDays);
                }
                else
                {
                    DirectRestorePartsReport.WriteKept(output, state);
                }

                return Task.FromResult(0);
            }));
        }

        {
            var destinationOption = new Option<string>("--destination")
            {
                Description = "The declared destination to look in, by name.",
                Required = true,
            };
            var command = new Command(
                "discover",
                "List the archives a declared destination holds, by descriptor alone — no credential involved "
                + "(ADR-0061). What a rebuilt machine sees before it adopts anything.");
            command.Options.Add(destinationOption);
            command.Options.Add(stateOption);
            command.Options.Add(connectOption);
            command.Options.Add(fingerprintOption);
            root.Subcommands.Add(command);

            command.SetAction((parse, cancellationToken) => GuardAsync(() => WithServiceClientAsync(parse, async client =>
            {
                var destination = parse.GetValue(destinationOption)!;
                var listing = await AskAsync<ArchivesDiscoveredResult>(
                    client, new DiscoverArchivesCommand(destination), cancellationToken).ConfigureAwait(false);

                if (listing.Archives.Count == 0)
                {
                    output.WriteLine(Strings.FormatCliApplication_DestinationHoldsNoArchives(destination));
                }

                foreach (var archive in listing.Archives)
                {
                    var created = DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Min(archive.CreatedAt, long.MaxValue))
                        .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                    var owner = archive.OwnedBySet is { } set
                        ? Strings.FormatCliApplication_ArchiveOwnedBySet(set)
                        : archive.SameInstallation ? Strings.CliApplication_ArchiveThisInstallation : Strings.CliApplication_ArchiveNobodyYet;
                    output.WriteLine(Strings.FormatCliApplication_ArchiveRow(
                        archive.RepositoryId, created, OperationGateway.Count(archive.SnapshotObjects).PadLeft(3), archive.CreatedBy, owner));
                }

                foreach (var warning in listing.Warnings)
                {
                    error.WriteLine(Strings.FormatCliApplication_WarningLine(warning));
                }

                return 0;
            }, cancellationToken)));
        }

        {
            var destinationOption = new Option<string>("--destination")
            {
                Description = "The declared destination the archive was discovered at.",
                Required = true,
            };
            var repositoryOption = new Option<string>("--repository")
            {
                Description = "The archive's repository id, thirty-two hex characters, as `discover` listed it.",
                Required = true,
            };
            var nameOption = new Option<string?>("--name")
            {
                Description = "Adopt the set under this name instead of the one the archive recorded.",
            };
            var rootsOption = new Option<string[]>("--root")
            {
                Description = "A root folder to capture, instead of the ones the archive recorded. Repeatable.",
                AllowMultipleArgumentsPerToken = false,
            };
            var scheduleOption = new Option<string?>("--schedule")
            {
                Description = "The set's schedule, instead of the one the archive recorded.",
            };
            var confirmOption = new Option<bool>("--confirm")
            {
                Description = "Adopt the set as the preview shows it. Without this, adopt only shows what the archive "
                    + "recorded and adopts nothing (FR-DR-009).",
            };
            var command = new Command(
                "adopt",
                "Take one of a destination's archives back under its original repository and set ids, with the "
                + "passphrase it was written with (ADR-0061). It first shows the set the archive records — each "
                + "root folder's recorded path and whether it is on this machine, the schedule, the rules and "
                + "what the set would delete by — and adopts only with --confirm; the next backup is then "
                + "incremental. The passphrase is derived HERE against the archive's own salt, proved against its "
                + "sealing key, and only a sealed envelope reaches the service.");
            command.Options.Add(destinationOption);
            command.Options.Add(repositoryOption);
            command.Options.Add(passphraseEnvOption);
            command.Options.Add(nameOption);
            command.Options.Add(rootsOption);
            command.Options.Add(scheduleOption);
            command.Options.Add(confirmOption);
            command.Options.Add(stateOption);
            command.Options.Add(connectOption);
            command.Options.Add(fingerprintOption);
            root.Subcommands.Add(command);

            command.SetAction((parse, cancellationToken) => GuardAsync(() =>
            {
                // Refused before anything dials: the mistakes a person makes on
                // the worst morning of their computing life should each say
                // what to do next.
                var destination = parse.GetValue(destinationOption)!;
                var repositoryId = parse.GetValue(repositoryOption)!.Trim().ToLowerInvariant();
                if (repositoryId.Length != 32 || !repositoryId.All(Uri.IsHexDigit))
                {
                    throw new CliFailureException(
                        Strings.FormatCliApplication_NotRepositoryId(repositoryId, destination));
                }

                if (parse.GetValue(passphraseEnvOption) is not { Length: > 0 } passphraseVariable)
                {
                    throw new CliFailureException(
                        Strings.CliApplication_NamePassphraseEnv);
                }

                return WithServiceClientAsync(parse, async client =>
                {
                    var description = await AskAsync<ServiceDescriptionResult>(
                        client, new DescribeServiceCommand(), cancellationToken).ConfigureAwait(false);
                    if (description.RestoreGrantRecipient is not { Length: > 0 } recipientHex)
                    {
                        throw new CliFailureException(Strings.CliApplication_ServiceDoesNotPublishGrant);
                    }

                    // The facts to derive against come from the service's own
                    // discovery, exactly as the console's ceremony takes them.
                    var listing = await AskAsync<ArchivesDiscoveredResult>(
                        client, new DiscoverArchivesCommand(destination), cancellationToken).ConfigureAwait(false);
                    var archive = listing.Archives.FirstOrDefault(candidate =>
                        string.Equals(candidate.RepositoryId, repositoryId, StringComparison.OrdinalIgnoreCase))
                        ?? throw new CliFailureException(
                            Strings.FormatCliApplication_DestinationHoldsNoArchive(destination, repositoryId));

                    string envelope;
                    using (var passphrase = CliSession.ReadPassphrase(passphraseVariable))
                    using (var authority = WriteOnlyDerivation.Derive(
                        passphrase,
                        new Argon2Parameters
                        {
                            MemoryKiB = archive.KdfMemoryKib, Iterations = archive.KdfIterations, Parallelism = archive.KdfParallelism,
                        },
                        Convert.FromHexString(archive.KdfSalt),
                        KdfValidationMode.OpenRepository))
                    {
                        if (!authority.Credential.SealingPublicKey.SequenceEqual(Convert.FromHexString(archive.SealingPublicKey)))
                        {
                            throw new CliFailureException(
                                Strings.CliApplication_PassphraseDoesNotReproduce);
                        }

                        envelope = Convert.ToHexStringLower(
                            WriteOnlyProvisioning.SealProvision(
                                Convert.FromHexString(recipientHex), authority, Convert.FromHexString(archive.KdfSalt),
                                new Argon2Parameters
                                {
                                    MemoryKiB = archive.KdfMemoryKib, Iterations = archive.KdfIterations, Parallelism = archive.KdfParallelism,
                                }));
                    }

                    // What the archive recorded, shown before anything takes
                    // effect (FR-DR-009): the preview writes nothing, and
                    // without --confirm nothing more is asked of the service.
                    var preview = await AskAsync<AdoptionPreviewResult>(
                        client, new PreviewAdoptionCommand(destination, archive.RepositoryId, envelope), cancellationToken)
                        .ConfigureAwait(false);
                    output.WriteLine(preview.SetName is { } recordedName
                        ? Strings.FormatCliApplication_AdoptionRecordsSet(preview.RepositoryId, destination, recordedName, preview.SetId)
                        : Strings.FormatCliApplication_AdoptionRecordsNoSet(preview.RepositoryId, destination));
                    foreach (var recorded in preview.Roots)
                    {
                        var shownLabel = recorded.Label is { } label ? $"  [{label}]" : string.Empty;
                        output.WriteLine(recorded.Resolves
                            ? Strings.FormatCliApplication_AdoptionRootHere(recorded.RecordedPath, shownLabel)
                            : Strings.FormatCliApplication_AdoptionRootNotHere(recorded.RecordedPath, shownLabel));
                    }

                    output.WriteLine($"  schedule  {preview.Schedule ?? "(manual)"}");
                    foreach (var rule in preview.IncludeRules)
                    {
                        output.WriteLine($"  include   {rule}");
                    }

                    foreach (var rule in preview.ExcludeRules)
                    {
                        output.WriteLine($"  exclude   {rule}");
                    }

                    output.WriteLine(Strings.FormatCliApplication_AdoptionHistory(OperationGateway.Count(preview.SnapshotCount)));
                    foreach (var line in preview.Lines)
                    {
                        output.WriteLine($"  {line}");
                    }

                    if (!parse.GetValue(confirmOption))
                    {
                        output.WriteLine(Strings.CliApplication_NothingAdopted);
                        return 2;
                    }

                    var roots = parse.GetValue(rootsOption) is { Length: > 0 } given
                        ? given.Select(path => new BackupRootDescriptor(path)).ToList()
                        : null;
                    var adopted = await AskAsync<ArchiveAdoptedResult>(
                        client,
                        new AdoptArchiveCommand(
                            destination, archive.RepositoryId, envelope,
                            SetName: parse.GetValue(nameOption), Roots: roots, Schedule: parse.GetValue(scheduleOption),
                            Confirmation: preview.Confirmation),
                        cancellationToken).ConfigureAwait(false);

                    output.WriteLine(adopted.AlreadyAdopted
                        ? Strings.FormatCliApplication_AdoptionAlreadyConfigured(adopted.SetName, adopted.SetId, adopted.RepositoryId, destination)
                        : Strings.FormatCliApplication_Adopted(adopted.SetName, adopted.SetId, adopted.RepositoryId, destination));
                    foreach (var root in adopted.Roots)
                    {
                        output.WriteLine($"  root      {root.Path}{(root.Label is { } label ? $"  [{label}]" : string.Empty)}");
                    }

                    output.WriteLine($"  schedule  {adopted.Schedule ?? "(manual)"}");
                    output.WriteLine(adopted.WriterIdentityResumed
                        ? Strings.FormatCliApplication_AdoptedHistoryResumed(OperationGateway.Count(adopted.SnapshotCount))
                        : Strings.FormatCliApplication_AdoptedHistoryNotResumed(OperationGateway.Count(adopted.SnapshotCount)));
                    foreach (var line in adopted.Lines)
                    {
                        output.WriteLine($"  {line}");
                    }

                    return adopted.MissingRoots.Count == 0 ? 0 : 2;
                }, cancellationToken);
            }));
        }

        // ---------------------------------------------------------------- logs

        {
            var levelFilterOption = new Option<string?>("--level")
            {
                Description = "Show records at this level and above: trace, debug, information, warning, error, critical.",
            };
            var sinceOption = new Option<long>("--since")
            {
                Description = "Start after this sequence number. 0 starts at the oldest record still held.",
            };
            var tailOption = new Option<int>("--tail")
            {
                Description = "Show at most this many of the most recent records.",
                DefaultValueFactory = _ => 50,
            };
            var followOption = new Option<bool>("--follow")
            {
                Description = "Keep reading as records arrive, until interrupted.",
            };

            var command = WithRemoteCapableSession(new Command(
                "logs",
                "Read the service's diagnostic log (ADR-0043 §6). Needs a running service: the records live "
                + "in its memory, so there is no --direct equivalent."));
            command.Options.Add(levelFilterOption);
            command.Options.Add(sinceOption);
            command.Options.Add(tailOption);
            command.Options.Add(followOption);

            command.SetAction((parse, cancellationToken) => GuardAsync(async () =>
            {
                // The one read verb with no local path. Every other one can fall
                // back to reading the repository itself; this cannot, because the
                // ring is in the running service's memory and a service that is
                // not running has no log to show. So it takes the service's
                // address directly — --state for the local binding, --connect for
                // a paired one — and never opens a repository it does not need.
                var remote = ResolveRemote(parse, direct: false);
                var state = parse.GetValue(stateOption);
                if (remote is null && state is not { Length: > 0 })
                {
                    throw new CliFailureException(
                        Strings.CliApplication_LogsReadsRunningService);
                }

                var level = parse.GetValue(levelFilterOption);
                var tail = Math.Max(parse.GetValue(tailOption), 1);
                var follow = parse.GetValue(followOption);
                var cursor = parse.GetValue(sinceOption);

                async ValueTask<LogRecordsResult> ReadAsync(long since, int maximum)
                {
                    var request = new ReadLogCommand(since, maximum, level);
                    if (remote is { } target)
                    {
                        return await QueryRemoteAsync<LogRecordsResult>(target, request, cancellationToken)
                            .ConfigureAwait(false);
                    }

                    LocalServiceClient client;
                    try
                    {
                        client = await LocalServiceClient.ConnectAsync(
                            state!, "fallbackplan-cli", cancellationToken).ConfigureAwait(false);
                        await new SessionCache(state!)
                            .PresentAsync(client, cancellationToken).ConfigureAwait(false);
                    }
                    catch (ServiceConnectionException unreachable)
                    {
                        // Nothing listening is an ordinary condition here, not a
                        // crash. Everywhere else in the CLI it means "do the work
                        // in this process instead"; this verb has no such
                        // fallback, so it has to say what it found.
                        throw new CliFailureException(
                            Strings.FormatCliApplication_LogsHeldRunningService(unreachable.Message),
                            unreachable);
                    }

                    await using (client.ConfigureAwait(false))
                    {
                        return await client.ExecuteAsync(request, cancellationToken).ConfigureAwait(false) switch
                        {
                            LogRecordsResult page => page,
                            ServiceError failure => throw new CliFailureException(failure.Message),
                            var other => throw new CliFailureException(
                                Strings.FormatCliApplication_ServiceAnswered(other.GetType().Name)),
                        };
                    }
                }

                if (remote is not null)
                {
                    // Said once, because it changes what the records mean: a
                    // paired console reads redacted, so a path is a hash here
                    // and the whole path on the machine that holds the files.
                    error.WriteLine(Strings.CliApplication_ModeRemoteRedacted);
                }

                var first = await ReadAsync(cursor, tail).ConfigureAwait(false);
                WriteLogPage(first, output, error);
                cursor = first.NextSequence;

                while (follow && !cancellationToken.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
                    var page = await ReadAsync(cursor, 200).ConfigureAwait(false);
                    WriteLogPage(page, output, error);
                    cursor = page.NextSequence;
                }

                return 0;
            }));
        }

        // -------------------------------------------------- diagnostics-export

        {
            var fileArgument = new Argument<string>("file")
            {
                Description = "Where to write the bundle. A file already there is left alone.",
            };
            var includePathsOption = new Option<bool>("--include-paths")
            {
                Description = "Also include plaintext paths: the folders you back up, where your destinations are, "
                    + "the names of files in the log, and the text of errors, which often names them. Path names "
                    + "can say more about a person than the files' contents do.",
            };

            var command = WithRemoteCapableSession(new Command(
                "diagnostics-export",
                "Write a diagnostic bundle to send to whoever is helping you (ADR-0081): the service's log, "
                + "versions, configuration, status, open notices and recent jobs, without credentials or keys, "
                + "and without paths unless --include-paths. Needs a running service: the log is in its memory."));
            command.Arguments.Add(fileArgument);
            command.Options.Add(includePathsOption);

            command.SetAction((parse, cancellationToken) => GuardAsync(async () =>
            {
                // First, before any service is asked: the file is the person's to
                // send, and a file already at that path is somebody's too.
                var file = Path.GetFullPath(parse.GetValue(fileArgument)!);
                if (File.Exists(file) || Directory.Exists(file))
                {
                    throw new CliFailureException(
                        Strings.FormatCliApplication_AlreadyExistsDiagnosticsExport(file));
                }

                var remote = ResolveRemote(parse, direct: false);
                var state = parse.GetValue(stateOption);
                if (remote is null && state is not { Length: > 0 })
                {
                    throw new CliFailureException(
                        Strings.CliApplication_DiagnosticsExportAsksRunning);
                }

                var includePaths = parse.GetValue(includePathsOption);
                if (includePaths)
                {
                    // Said before anything is built, where the person who typed
                    // the flag is looking (architecture 10 §4).
                    error.WriteLine(Strings.CliApplication_DiagnosticsIncludesPaths);
                }

                var request = new ExportDiagnosticsCommand(includePaths);
                DiagnosticBundleResult bundle;
                if (remote is { } target)
                {
                    bundle = await QueryRemoteAsync<DiagnosticBundleResult>(target, request, cancellationToken)
                        .ConfigureAwait(false);
                }
                else
                {
                    LocalServiceClient client;
                    try
                    {
                        client = await LocalServiceClient.ConnectAsync(
                            state!, "fallbackplan-cli", cancellationToken).ConfigureAwait(false);
                        await new SessionCache(state!)
                            .PresentAsync(client, cancellationToken).ConfigureAwait(false);
                    }
                    catch (ServiceConnectionException unreachable)
                    {
                        throw new CliFailureException(
                            Strings.FormatCliApplication_BundleBuiltRunningService(unreachable.Message),
                            unreachable);
                    }

                    await using (client.ConfigureAwait(false))
                    {
                        bundle = await client.ExecuteAsync(request, cancellationToken).ConfigureAwait(false) switch
                        {
                            DiagnosticBundleResult built => built,
                            ServiceError failure => throw new CliFailureException(failure.Message),
                            var other => throw new CliFailureException(
                                Strings.FormatCliApplication_ServiceAnswered(other.GetType().Name)),
                        };
                    }
                }

                var bytes = Convert.FromBase64String(bundle.ContentBase64);
                var directory = Path.GetDirectoryName(file);
                if (directory is { Length: > 0 })
                {
                    Directory.CreateDirectory(directory);
                }

                // CreateNew, so a file that appeared since the check above is
                // still not written over.
                await using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                }

                var length = OperationGateway.Count(bytes.Length);
                var records = OperationGateway.Count(bundle.LogRecords);
                var older = OperationGateway.Count(bundle.LogRecordsLeftOut);
                output.WriteLine((bundle.LogRecordsLeftOut > 0, bundle.IncludesPaths) switch
                {
                    (false, false) => Strings.FormatCliApplication_DiagnosticsWrote(file, length, records),
                    (false, true) => Strings.FormatCliApplication_DiagnosticsWroteWithPaths(file, length, records),
                    (true, false) => Strings.FormatCliApplication_DiagnosticsWroteLeftOut(file, length, records, older),
                    (true, true) => Strings.FormatCliApplication_DiagnosticsWroteLeftOutWithPaths(file, length, records, older),
                });
                return 0;
            }));
        }

        // -------------------------------------------------------------- status

        {
            var command = WithRemoteCapableSession(new Command(
                "status", "Per-set protection status (architecture 10 §1) — captured is never protected, degraded is never unrecoverable. With --connect, the remote service's status."));

            command.SetAction((parse, cancellationToken) => GuardAsync(async () =>
            {
                if (ResolveRemote(parse, direct: false) is { } target)
                {
                    var result = await QueryRemoteAsync<StatusResult>(
                        target, new GetStatusCommand(), cancellationToken).ConfigureAwait(false);

                    error.WriteLine(Strings.FormatCliApplication_ModeRemoteAnswered(result.MachineName));
                    WriteServiceStatus(output, result);
                    return 0;
                }

                // No repository named: service-only, against the shared
                // default installation (FR-SVC-016).
                if (parse.GetValue(repoOption) is not { Length: > 0 })
                {
                    WriteServiceStatus(output, await QueryLocalServiceAsync<StatusResult>(
                        parse.GetValue(stateOption), new GetStatusCommand(), cancellationToken).ConfigureAwait(false));
                    return 0;
                }

                using var session = await OpenSessionAsync(parse, cancellationToken).ConfigureAwait(false);
                using var catalogue = Catalogue.Open(session.CataloguePath, session.Repository.RepositoryId, catalogueLogger);
                var configuration = ClientConfiguration.Load(session.ConfigurationPath);
                var jobs = JobStateStore.Open(session.StateDirectory);
                var repoPath = Repo(parse);

                var findings = catalogue.Findings();
                var requiredMissing = findings.Any(finding =>
                    finding.Kind is DamageKind.MissingBlob or DamageKind.MissingIndexObject);
                var ledger = DestinationSyncStore.Open(session.StateDirectory);
                var snapshots = catalogue.EnumerateSnapshots();

                var sets = configuration.BackupSets.Count > 0
                    ? configuration.BackupSets
                    : [new BackupSetConfiguration
                       {
                           Id = Hex(session.BackupSetId), Name = Strings.CliApplication_StatusDefaultSet, Roots = [],
                       }];

                foreach (var set in sets)
                {
                    var setId = Convert.FromHexString(set.Id);
                    var latest = snapshots.FirstOrDefault(row => row.BackupSetId.Span.SequenceEqual(setId));

                    // The destination matrix (ADR-0034): one row per declared
                    // destination, from the sync ledger. The failure-domain
                    // fact (PT-8) is a device-identity comparison for a local
                    // path, conservative when the platform cannot say; a peer
                    // or cloud destination is another machine by construction.
                    var lastCompleted = jobs.LastCompleted(set.Id)?.UpdatedAt ?? 0;
                    var destinations = new List<DestinationStatusInput>();
                    foreach (var reference in set.Destinations)
                    {
                        destinations.Add(DestinationStatus.Describe(
                            reference.Ref,
                            configuration.FindDestination(reference.Ref),
                            [.. set.Roots.Select(root => root.Path)],
                            ledger.Find(set.Id, reference.Ref),
                            lastCompleted,
                            (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                            DeviceProbe.DeviceOf,
                            hasSnapshot: latest is not null));
                    }

                    var status = StatusDeriver.Derive(new StatusInputs
                    {
                        LatestSnapshotAt = latest?.CapturedAt,
                        LatestCaptureStatus = latest?.CaptureStatus,
                        Destinations = destinations,
                        DamageFindings = findings.Count,
                        RequiredObjectsMissing = requiredMissing,
                    });

                    string? nextRun = null;
                    if (!string.IsNullOrWhiteSpace(set.Schedule) &&
                        FallbackPlan.Application.Schedule.TryParse(set.Schedule!, out var schedule, out _))
                    {
                        var anchor = jobs.ScheduleAnchor(set.Id);
                        nextRun = schedule!.NextRun(anchor, DateTimeOffset.Now)
                            .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                    }

                    WriteLocalSetStatus(output, set.Name, status, latest?.CapturedAt, nextRun);
                }

                return 0;
            }));
        }

        return await root.Parse(args).InvokeAsync(configuration).ConfigureAwait(false);

    }

    /// <summary>
    /// Writes one page of log records, and says when records were missed.
    /// </summary>
    /// <param name="page">The page the service answered with.</param>
    /// <param name="output">Where the records go.</param>
    /// <param name="error">Where the gap notice goes, so a redirect keeps the records clean.</param>
    /// <remarks>
    /// The dropped notice is not decoration. A reader that has fallen behind the
    /// ring has missed records, which is a different fact from a quiet service,
    /// and a client that renders the two alike will one day have somebody
    /// reporting that nothing happened during the hour everything did.
    /// </remarks>
    internal static void WriteLogPage(LogRecordsResult page, TextWriter output, TextWriter error)
    {
        if (page.Dropped)
        {
            error.WriteLine(Strings.CliApplication_LogRecordsDropped);
        }

        foreach (var record in page.Records)
        {
            output.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"{record.Sequence,-8}  " +
                $"{DateTimeOffset.FromUnixTimeMilliseconds(record.TimestampUnixMilliseconds):u}  " +
                $"{record.Level,-11}  {record.EventId,-5}  {record.Category}  {record.Message}"));

            if (record.ExceptionType is { Length: > 0 })
            {
                output.WriteLine($"{string.Empty,-8}  {record.ExceptionType}: {record.ExceptionMessage}");
            }
        }
    }

    /// <summary>
    /// A verification claim rendered as coverage and age — the only form
    /// `verified` is allowed to take (10 §1.2) — or nothing when no pass has
    /// ever proven bytes at a destination.
    /// </summary>
    internal static string DescribeVerification(FallbackPlan.Domain.Status.VerificationDetail? verification) =>
        verification is { } detail
            ? Strings.FormatCliApplication_StatusVerified(
                detail.Coverage.ToString("P0", CultureInfo.InvariantCulture),
                DateTimeOffset.FromUnixTimeMilliseconds((long)detail.VerifiedAtUnixMilliseconds)
                    .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))
            : string.Empty;

    /// <summary>
    /// The last restore drill, in three states rather than two (ADR-0054):
    /// never run, run and passed, run and failed.
    /// </summary>
    /// <remarks>
    /// <c>drill:never</c> is printed rather than omitted, deliberately. A
    /// blank column reads as "nothing to report", and "nobody has tried to
    /// recover from this destination" is very much something to report — it
    /// means the same thing a failure does about whether recovery is known to
    /// work, and differs only in whether anything is known to be wrong.
    /// <para>
    /// A passed drill whose row kept what it read says so beside the token
    /// (contract 1.108, ADR-0054 Amendment 9). A row that kept none says
    /// nothing, which is not the same as nothing read.
    /// </para>
    /// <para>
    /// A pass with a stated limit is still a pass, and its token must not
    /// read as a plain one (ADR-0054 Amendment 2, Amendment 10): a write-only
    /// set's says how far it proved, and any other says it had a limit, whose
    /// words <see cref="DescribeDrillLimit"/> gives under the row.
    /// </para>
    /// </remarks>
    internal static string DescribeDrill(DestinationStatusDescriptor row)
    {
        ThrowHelper.ThrowIfNull(row);
        if (row.DrilledAt is not { } drilled)
        {
            return Strings.CliApplication_TokenDrillNever;
        }

        var token = row.DrillFailure is null
            ? Strings.FormatCliApplication_TokenDrillPassed(TokenDay(drilled))
            : Strings.FormatCliApplication_TokenDrillFailed(TokenDay(drilled));
        if (row.DrillFailure is not null)
        {
            return token;
        }

        var qualifiers = new List<string>(2);
        if (row.DrillLimit is { } limit)
        {
            // A pre-1.116 service sends no mark, and its limit opens in English.
            qualifiers.Add((row.DrillContentSealed ?? limit.StartsWith(DrillLimits.SealedContentPrefix, StringComparison.Ordinal))
                ? Strings.CliApplication_DrillAsFarAsSealed
                : Strings.CliApplication_DrillWithLimit);
        }

        if (row.DrillReadBytes is { } read)
        {
            qualifiers.Add(Strings.FormatCliApplication_DrillRead(OperationGateway.Count(read)));
        }

        return qualifiers.Count == 0 ? token : $"{token} ({string.Join(", ", qualifiers)})";
    }

    /// <summary>
    /// A set's derived state in the word a person reads (architecture 10
    /// §1.1), as the web console labels it.
    /// </summary>
    /// <remarks>
    /// A state this build has never heard of is printed as its number rather
    /// than guessed at: a newer service may derive one.
    /// </remarks>
    internal static string StateWord(ProtectionState state) => state switch
    {
        ProtectionState.NeverBackedUp => Strings.CliApplication_StateNeverBackedUp,
        ProtectionState.Captured => Strings.CliApplication_StateCaptured,
        ProtectionState.Protected => Strings.CliApplication_StateProtected,
        ProtectionState.Verified => Strings.CliApplication_StateVerified,
        ProtectionState.Degraded => Strings.CliApplication_StateDegraded,
        ProtectionState.Unrecoverable => Strings.CliApplication_StateUnrecoverable,
        _ => ((int)state).ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>
    /// A service-answered <c>status</c>, local or remote: what governs every
    /// row, then the notices, then the matrix beneath the roll-up (ADR-0028
    /// §8), a verification claim always a coverage and a date, never a bare
    /// tick (10 §1.2).
    /// </summary>
    internal static void WriteServiceStatus(TextWriter output, StatusResult result)
    {
        ThrowHelper.ThrowIfNull(output);
        ThrowHelper.ThrowIfNull(result);

        // Above the matrix, because it governs every row below it:
        // a shut window is why a set that reads "due" is not
        // running (ADR-0069). Omitted entirely when there is no
        // window, which is also what an older service says.
        if (result.BackgroundWindow is { } window)
        {
            var changes = DateTimeOffset.FromUnixTimeMilliseconds((long)window.ChangesAt)
                .ToLocalTime()
                .ToString("u", CultureInfo.InvariantCulture);
            output.WriteLine(
                window.Open
                    ? Strings.FormatCliApplication_StatusWindowOpen(window.Text, changes)
                    : Strings.FormatCliApplication_StatusWindowShut(window.Text, changes));
        }

        // Beside the window, and for the same reason: a paced
        // transfer reads as a slow one (contract 1.43, ADR-0074).
        // Omitted entirely when nothing is limited.
        if (result.BackgroundLimits is { } limits)
        {
            if (limits.ReadLimit is { } reads)
            {
                output.WriteLine(Strings.FormatCliApplication_StatusReadsLimited(reads.Text));
            }

            foreach (var transfer in limits.TransferLimits)
            {
                output.WriteLine(Strings.FormatCliApplication_StatusTransfersLimited(transfer.DestinationName, transfer.Text));
            }

            // A share of the whole machine, said so (ADR-0200):
            // a per-core reader takes "25%" for a quarter core.
            if (limits.CpuLimit is { } cpu)
            {
                output.WriteLine(Strings.FormatCliApplication_StatusWorkLimited(cpu.Text));
            }
        }

        foreach (var notice in result.Notices)
        {
            output.WriteLine(Strings.FormatCliApplication_NoticeLine(notice));
        }

        foreach (var set in result.Sets)
        {
            WriteSetStatus(output, set, result.ObservedAt);
        }
    }

    /// <summary>
    /// One set of a service-answered <c>status</c>: its state and when it runs
    /// next, with its tokens, then its warnings, why it read live, and its
    /// destinations' rows.
    /// </summary>
    /// <remarks>
    /// The warnings sit under the set's own line, as a status read here
    /// prints them: the state says what, the warnings say why and what to do
    /// (10 §1, NFR-OPS-002).
    /// </remarks>
    private static void WriteSetStatus(TextWriter output, BackupSetStatusDescriptor set, ulong observedAt)
    {
        ThrowHelper.ThrowIfNull(output);
        ThrowHelper.ThrowIfNull(set);
        var next = Strings.FormatCliApplication_StatusNext(set.NextRun ?? Strings.CliApplication_StatusManual);
        output.WriteLine(
            $"{set.SetName,-20} {StateWord(set.Status.State),-15} {next}{DescribeVerification(set.Status.Verification)}{(DescribeFullWalk(set) is { Length: > 0 } walked ? $"  {walked}" : string.Empty)}{(DescribeNextFullWalk(set, observedAt) is { Length: > 0 } nextWalk ? $"  {nextWalk}" : string.Empty)}{(DescribePending(set) is { Length: > 0 } waiting ? $"  {waiting}" : string.Empty)}{(DescribeToFetch(set) is { Length: > 0 } fetching ? $"  {fetching}" : string.Empty)}{(DescribeNotFetched(set) is { Length: > 0 } missed ? $"  {missed}" : string.Empty)}{(DescribeNotListed(set) is { Length: > 0 } unlisted ? $"  {unlisted}" : string.Empty)}{(DescribeLeavesOnlineOnly(set) is { Length: > 0 } left ? $"  {left}" : string.Empty)}{(DescribeCapturesThroughVolumeSnapshot(set) is { Length: > 0 } asks ? $"  {asks}" : string.Empty)}{(DescribeReadLive(set) is { Length: > 0 } live ? $"  {live}" : string.Empty)}");
        foreach (var warning in set.Status.Warnings)
        {
            output.WriteLine($"{string.Empty,-20} {Strings.FormatCliApplication_WarningLine(warning)}");
        }

        foreach (var line in ReadLiveLines(set))
        {
            output.WriteLine($"{string.Empty,-20} {line}");
        }

        foreach (var row in set.Destinations)
        {
            WriteDestinationRow(output, row);
        }
    }

    /// <summary>
    /// One set of a <c>status</c> read here: its state, when it was last
    /// protected and when it runs next, then its warnings.
    /// </summary>
    /// <param name="output">Where the lines go.</param>
    /// <param name="name">The set's name.</param>
    /// <param name="status">The set's derived status.</param>
    /// <param name="lastCapturedAt">When its newest backup was captured, Unix milliseconds; null for none.</param>
    /// <param name="nextRun">When its schedule runs it next; null where it runs only when asked.</param>
    internal static void WriteLocalSetStatus(
        TextWriter output, string name, BackupSetStatus status, ulong? lastCapturedAt, string? nextRun)
    {
        ThrowHelper.ThrowIfNull(output);
        ThrowHelper.ThrowIfNull(status);
        var last = lastCapturedAt is { } at
            ? DateTimeOffset.FromUnixTimeMilliseconds((long)at).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
            : Strings.CliApplication_StatusNeverProtected;
        var when = Strings.FormatCliApplication_StatusLastNext(last, nextRun ?? Strings.CliApplication_StatusManual);
        output.WriteLine($"{name,-20} {StateWord(status.State),-15} {when}{DescribeVerification(status.Verification)}");
        foreach (var warning in status.Warnings)
        {
            output.WriteLine($"{string.Empty,-20} {Strings.FormatCliApplication_WarningLine(warning)}");
        }
    }

    /// <summary>
    /// One destination's row of a service-answered <c>status</c>, and the
    /// lines under it.
    /// </summary>
    internal static void WriteDestinationRow(TextWriter output, DestinationStatusDescriptor row)
    {
        ThrowHelper.ThrowIfNull(output);
        ThrowHelper.ThrowIfNull(row);
        output.WriteLine(
            $"  -> {row.Name,-18} {row.Kind,-11} {RowStateWord(row.State),-13} {row.FailureDomain,-13} {ProofWord(row.Verification),-21} {DescribeDrill(row)}{(DescribeSweep(row) is { Length: > 0 } sweep ? $" {sweep}" : string.Empty)}{(row.Detail is null ? string.Empty : $" {row.Detail}")}");
        output.WriteLine($"     {DescribeFilesNotBackedUp(row)}");
        if (DescribeDrillFailure(row) is { } drillFailure)
        {
            output.WriteLine($"     {drillFailure}");
        }

        if (DescribeDrillLimit(row) is { } drillLimit)
        {
            output.WriteLine($"     {drillLimit}");
        }

        if (DescribeRequests(row) is { } requests)
        {
            output.WriteLine($"     {requests}");
        }

        if (DescribeArchivedMetadata(row) is { } archived)
        {
            output.WriteLine($"     {archived}");
        }

        if (DescribeNewBackupProof(row) is { } proof)
        {
            output.WriteLine($"     {proof}");
        }
    }

    /// <summary>
    /// A destination row's state in the word the status matrix says it in,
    /// as architecture 10 §1.1 spells the states.
    /// </summary>
    /// <remarks>
    /// The kind and the failure domain beside it are printed as the
    /// configuration spells them, so a person reads back what they write. A
    /// state this build has never heard of is said as it came.
    /// </remarks>
    internal static string RowStateWord(string state) => state switch
    {
        "in-sync" => Strings.CliApplication_RowInSync,
        "behind" => Strings.CliApplication_RowBehind,
        "unavailable" => Strings.CliApplication_RowUnavailable,
        "failed" => Strings.CliApplication_RowFailed,
        "not-supported" => Strings.CliApplication_RowNotSupported,
        _ => state,
    };

    /// <summary>
    /// Where a destination stands on proving itself, in the word the status
    /// matrix says it in; one this build has never heard of is said as it
    /// came.
    /// </summary>
    internal static string ProofWord(string proof) => proof switch
    {
        "proven" => Strings.CliApplication_ProofProven,
        "unprovable (accepted)" => Strings.CliApplication_ProofUnprovable,
        "unproven" => Strings.CliApplication_ProofUnproven,
        "stale" => Strings.CliApplication_ProofStale,
        _ => proof,
    };

    /// <summary>
    /// How far behind the destination is, for the line under its row
    /// (FR-DEST-004, ADR-0088 Amendment 2): how many of the set's newest
    /// backup's files it does not hold all the content of.
    /// </summary>
    /// <remarks>
    /// Every file reads as backed up only where the destination holds the
    /// backup whole: its snapshot record goes last, so every file's content
    /// can be there while nothing yet lists the backup, and a count of none
    /// missing must not read as a backup that restores. Not counted is not
    /// none held. A set with no backup has nothing to count.
    /// </remarks>
    internal static string DescribeFilesNotBackedUp(DestinationStatusDescriptor row)
    {
        ThrowHelper.ThrowIfNull(row);
        if (row.FilesTotal is not { } total)
        {
            return Strings.CliApplication_FilesNothingBackedUp;
        }

        if (row.FilesHeld is not { } held)
        {
            return Strings.CliApplication_FilesNotCounted;
        }

        var of = total.ToString("N0", CultureInfo.InvariantCulture);
        var one = total == 1;
        if (held < total)
        {
            var missing = (total - held).ToString("N0", CultureInfo.InvariantCulture);
            return one
                ? Strings.FormatCliApplication_FileNotBackedUp(missing, of)
                : Strings.FormatCliApplication_FilesNotBackedUp(missing, of);
        }

        if (row.HoldsNewest)
        {
            return one ? Strings.FormatCliApplication_FileAllBackedUp(of) : Strings.FormatCliApplication_FilesAllBackedUp(of);
        }

        var whole = held.ToString("N0", CultureInfo.InvariantCulture);
        return one
            ? Strings.FormatCliApplication_FileHeldNotWhole(whole, of)
            : Strings.FormatCliApplication_FilesHeldNotWhole(whole, of);
    }

    /// <summary>
    /// What a passed drill could not prove, in its own words, for a line
    /// under the destination's row (ADR-0054 Amendment 10). Null where the
    /// drill stated no limit, where it failed, and where none has run.
    /// </summary>
    internal static string? DescribeDrillLimit(DestinationStatusDescriptor row)
    {
        ThrowHelper.ThrowIfNull(row);
        return row is { DrilledAt: not null, DrillFailure: null, DrillLimit: { } limit } ? Strings.FormatCliApplication_DrillLimit(limit) : null;
    }

    /// <summary>
    /// Why the last drill failed, in its own words, for a line under the
    /// destination's row (ADR-0054 Amendment 11): the token says only that
    /// it failed. Null where the drill passed and where none has run.
    /// </summary>
    /// <remarks>
    /// A drill's words name no file (ADR-0105), so they go wherever the
    /// status matrix goes.
    /// </remarks>
    internal static string? DescribeDrillFailure(DestinationStatusDescriptor row)
    {
        ThrowHelper.ThrowIfNull(row);
        return row is { DrilledAt: not null, DrillFailure: { } failure } ? Strings.FormatCliApplication_DrillFailed(failure) : null;
    }

    /// <summary>The role a peer records this console as, named with what it means, as the agent names it.</summary>
    /// <remarks>A role this build has never heard of is said by its number: a newer peer may record one.</remarks>
    internal static string DescribeRole(PeerRole role) => role switch
    {
        PeerRole.StoresHere => Strings.CliApplication_RoleStoresHere,
        PeerRole.StoresForUs => Strings.CliApplication_RoleStoresForUs,
        PeerRole.Both => Strings.CliApplication_RoleBoth,
        _ => ((int)role).ToString(CultureInfo.InvariantCulture),
    };

    // The specification's own vocabulary (06 §6), not a friendlier
    // paraphrase: "best-effort live capture" and "application-consistent"
    // are materially different promises, and softening either is how a
    // person ends up trusting a database restore they should not.
    // An unassigned value is printed rather than guessed at — a future
    // writer may use one this build has never heard of.
    /// <summary>
    /// How a snapshot was made consistent, as the repository format's
    /// specification names the method: the name a dump of its records prints
    /// beside the specification.
    /// </summary>
    internal static string ConsistencyName(byte method) => method switch
    {
        1 => "live",
        2 => "vss",
        3 => "filesystem-snapshot",
        4 => "application-quiesced",
        _ => string.Create(CultureInfo.InvariantCulture, $"unknown({method})"),
    };

    /// <summary>
    /// A kind of damage in the words a rebuild's finding says it in, as
    /// FR-MAN-012 names the fault classes, so each is told apart in every
    /// culture.
    /// </summary>
    /// <remarks>A kind this build has never heard of is said by its number rather than guessed at.</remarks>
    internal static string DamageWords(DamageKind kind) => kind switch
    {
        DamageKind.CatalogueCorruption => Strings.CliApplication_DamageCatalogueCorruption,
        DamageKind.MissingIndexObject => Strings.CliApplication_DamageMissingIndexObject,
        DamageKind.MissingBlob => Strings.CliApplication_DamageMissingBlob,
        DamageKind.CorruptRecord => Strings.CliApplication_DamageCorruptRecord,
        DamageKind.OrphanData => Strings.CliApplication_DamageOrphanData,
        DamageKind.SecurityFinding => Strings.CliApplication_DamageSecurityFinding,
        _ => ((int)kind).ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>How a snapshot was made consistent, in the word the snapshot listing says it in.</summary>
    /// <remarks>A method this build has never heard of is said by its number rather than guessed at.</remarks>
    internal static string ConsistencyWord(byte method) => method switch
    {
        1 => Strings.CliApplication_ConsistencyLive,
        2 => Strings.CliApplication_ConsistencyVss,
        3 => Strings.CliApplication_ConsistencyFilesystemSnapshot,
        4 => Strings.CliApplication_ConsistencyApplicationQuiesced,
        _ => Strings.FormatCliApplication_ConsistencyUnknown(method.ToString(CultureInfo.InvariantCulture)),
    };

    /// <summary>Whether a snapshot's capture completed, in the word the snapshot listing says it in.</summary>
    internal static string CaptureWord(byte status) =>
        status == 1 ? Strings.CliApplication_CaptureComplete : Strings.CliApplication_CapturePartial;

    /// <summary>
    /// Where a snapshot's signature stands, in the word the snapshot listing
    /// says it in: one that failed is shouted, as an alarm is.
    /// </summary>
    internal static string SignatureWord(int state) => state switch
    {
        1 => Strings.CliApplication_SignatureVerified,
        2 => Strings.CliApplication_SignatureBad,
        _ => Strings.CliApplication_SignatureUnverified,
    };

    /// <summary>An entry's kind as <c>ls</c> lists it read here, in a column as wide as the widest kind's word.</summary>
    internal static string KindColumn(EntryKind kind) => KindColumnOf(kind switch
    {
        EntryKind.DirectoryPlaceholder => Strings.CliApplication_KindDirectory,
        EntryKind.Symlink => Strings.CliApplication_KindLink,
        EntryKind.Special => Strings.CliApplication_KindSpecial,
        _ => Strings.CliApplication_KindFile,
    });

    /// <summary>An entry's kind as a service names it, in the column <c>ls</c> lists it in.</summary>
    internal static string KindColumn(string kind) => KindColumnOf(kind switch
    {
        "directory" => Strings.CliApplication_KindDirectory,
        "symlink" => Strings.CliApplication_KindLink,
        "special" => Strings.CliApplication_KindSpecial,
        _ => Strings.CliApplication_KindFile,
    });

    private static string KindColumnOf(string word) => word.PadRight(
        Math.Max(
            Math.Max(Strings.CliApplication_KindDirectory.Length, Strings.CliApplication_KindLink.Length),
            Math.Max(Strings.CliApplication_KindSpecial.Length, Strings.CliApplication_KindFile.Length)));

    /// <summary>One line of <c>jobs</c>: the job, when it started, its state in its word, and its detail.</summary>
    internal static string DescribeJobRow(JobDescriptor job)
    {
        ThrowHelper.ThrowIfNull(job);
        var started = DateTimeOffset.FromUnixTimeMilliseconds((long)job.StartedAt)
            .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        return $"{job.Id}  {started}  {ServiceGateway.StateWord(job.State),-21}  {job.Detail}";
    }

    /// <summary>
    /// Where a snapshot stands at one destination, as the snapshot listing
    /// says it: the destination's name, and the state in the word FR-SNP-003
    /// spells it.
    /// </summary>
    /// <remarks>
    /// The service sends each as "name: state". An entry that is not, or a
    /// state this build has never heard of, is said as it came: a newer
    /// service may send one.
    /// </remarks>
    internal static string DescribeSnapshotDestination(string entry)
    {
        ThrowHelper.ThrowIfNull(entry);
        var colon = entry.LastIndexOf(": ", StringComparison.Ordinal);
        if (colon < 0)
        {
            return entry;
        }

        var word = entry[(colon + 2)..] switch
        {
            "pending" => Strings.CliApplication_ReplicationPending,
            "replicating" => Strings.CliApplication_ReplicationReplicating,
            "durable" => Strings.CliApplication_ReplicationDurable,
            "verified" => Strings.CliApplication_ReplicationVerified,
            "degraded" => Strings.CliApplication_ReplicationDegraded,
            _ => null,
        };
        return word is null ? entry : Strings.FormatCliApplication_SnapshotAtDestination(entry[..colon], word);
    }

    /// <summary>One line of <c>snapshots</c>, as a service reports the snapshot.</summary>
    internal static string DescribeSnapshot(SnapshotDescriptor snapshot)
    {
        ThrowHelper.ThrowIfNull(snapshot);

        var capturedAt = DateTimeOffset.FromUnixTimeMilliseconds((long)snapshot.CapturedAt)
            .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        var captureStatus = CaptureWord(snapshot.CaptureStatus);
        var destinations = snapshot.Destinations is { Count: > 0 }
            ? "  " + string.Join(", ", snapshot.Destinations.Select(DescribeSnapshotDestination))
            : string.Empty;

        // A service too old to report the method says nothing rather than
        // claiming "live" on its behalf: those are different answers
        // (specification 06 §6). The clock follows the same rule.
        var consistency = snapshot.ConsistencyMethod is { } method
            ? $"  {ConsistencyWord(method)}"
            : string.Empty;
        var clock = DescribeClock(snapshot.ObservedClockSkewMs) is { } token ? $"  {token}" : string.Empty;

        // A time retention keeps the snapshot on account of (FR-GC-012,
        // contract 1.48), shouted as every alarm token is. A direction this
        // build has never heard of is printed as sent: dropping it would print
        // the line of a snapshot that fits.
        var implausible = snapshot.ImplausibleCaptureTime switch
        {
            null => string.Empty,
            "behind" => $"  {Strings.CliApplication_TokenImplausibleBehind}",
            "ahead" => $"  {Strings.CliApplication_TokenImplausibleAhead}",
            { } direction => $"  {Strings.FormatCliApplication_TokenImplausible(direction.ToUpperInvariant())}",
        };
        return string.Create(CultureInfo.InvariantCulture,
            $"{snapshot.SnapshotId}  {capturedAt}  {captureStatus,-8}  {Strings.FormatCliApplication_SnapshotFiles(OperationGateway.Count(snapshot.Files))}{consistency}{clock}{implausible}{destinations}");
    }

    /// <summary>
    /// How far the capturing machine's clock stood from its peer's
    /// (NFR-TIME-002, contract 1.47), or null where the capture had no reading.
    /// </summary>
    /// <remarks>
    /// The standalone recovery tool prints the same token, so the words are
    /// <see cref="ObservedClockSkewText"/>'s rather than this verb's own.
    /// </remarks>
    internal static string? DescribeClock(long? observedClockSkewMs) =>
        ObservedClockSkewText.Token(observedClockSkewMs);

    /// <summary>
    /// The deep sweep (contract 1.46): the day every stored object was last
    /// read back and matched its seal, or why there is no such day — or
    /// nothing, where no sweep exists to describe.
    /// </summary>
    /// <remarks>
    /// A stall comes first, whatever closed before it: a circuit stuck at a
    /// blob is the one thing here that needs a person. <c>manual</c> is a
    /// destination only a person's request reads in full, which "never" would
    /// make look overdue. <c>partial</c> is a circuit that closed past blobs
    /// the store holds only in an archival tier (ADR-0106), so not every
    /// stored object was read back.
    /// </remarks>
    internal static string DescribeSweep(DestinationStatusDescriptor row) => SweepToken(row.DeepSweep);

    /// <summary>
    /// What a cloud destination's store was asked over the window (contract
    /// 1.69, FR-DEST-019), by operation and in bytes both ways, or null where
    /// nothing is counted: a local path, a peer, a service before 1.69.
    /// </summary>
    /// <remarks>
    /// A count begun inside the window says when, because a week counted is
    /// not a month in which the store was asked that little.
    /// </remarks>
    internal static string? DescribeRequests(DestinationStatusDescriptor row)
    {
        ThrowHelper.ThrowIfNull(row);
        if (row.Requests is not { } asked)
        {
            return null;
        }

        var days = OperationGateway.Count(asked.Days);
        var puts = OperationGateway.Count(asked.Puts);
        var gets = OperationGateway.Count(asked.Gets);
        var heads = OperationGateway.Count(asked.Heads);
        var lists = OperationGateway.Count(asked.Lists);
        var deletes = OperationGateway.Count(asked.Deletes);
        var sent = OperationGateway.Count(asked.BytesSent);
        var received = OperationGateway.Count(asked.BytesReceived);
        return asked.Since is { } began
            ? Strings.FormatCliApplication_StatusRequestsSince(
                days, DateTimeOffset.FromUnixTimeMilliseconds((long)began).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                puts, gets, heads, lists, deletes, sent, received)
            : Strings.FormatCliApplication_StatusRequests(days, puts, gets, heads, lists, deletes, sent, received);
    }

    /// <summary>
    /// Reads the plan a restore is held to (ADR-0114), and holds it to the run
    /// asked before anything else is: the same snapshot, paths, target and
    /// destination, policy and landing (ADR-0117).
    /// </summary>
    /// <param name="file">The kept plan's file.</param>
    /// <param name="asked">The run the command line asks.</param>
    /// <exception cref="CliFailureException">The file is not a plan of this run.</exception>
    private static KeptPlan ReadKeptPlan(string file, RestoreRequest asked)
    {
        RestorePlanFile.Kept kept;
        try
        {
            kept = RestorePlanFile.Read(AtomicFile.ReadAllText(file));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new CliFailureException(Strings.FormatCliApplication_AsPlannedUnreadable(file, exception.Message));
        }

        // The run as kept, field by field, as the command line asks one
        // (ADR-0117): the same paths in any order, one path as one or as a
        // list of one, and the default target however it was spelled.
        var plan = kept.Request;
        var keptPaths = PathsOf(plan.Paths, plan.Path);
        var keptOriginal = string.Equals(plan.Target, "original", StringComparison.Ordinal);
        if (!string.Equals(plan.SnapshotId, asked.SnapshotId, StringComparison.OrdinalIgnoreCase)
            || !keptPaths.SetEquals(PathsOf(asked.Paths, asked.Path))
            || keptOriginal != asked.ToOriginal
            || (!keptOriginal && !SamePlace(plan.OutputDirectory, asked.OutputDirectory))
            || !string.Equals(plan.Existing, asked.Existing, StringComparison.Ordinal)
            || plan.InPlace != asked.InPlace)
        {
            var what = keptPaths.Count switch
            {
                0 => Strings.CliApplication_AsPlannedAllOfIt,
                1 => Strings.FormatCliApplication_AsPlannedPath(keptPaths.Single()),
                _ => Strings.FormatCliApplication_AsPlannedPaths(string.Join(", ", plan.Paths!)),
            };
            string?[] how =
            [
                keptOriginal
                    ? Strings.CliApplication_AsPlannedWhereItsFilesCameFrom
                    : plan.OutputDirectory ?? Strings.CliApplication_AsPlannedNowhereNamed,
                plan.Existing is { } existing ? $"--existing {existing}" : null,
                plan.InPlace ? Strings.CliApplication_AsPlannedInPlace : null,
            ];
            var where = string.Join(", ", how.OfType<string>());
            throw new CliFailureException(Strings.FormatCliApplication_AsPlannedAnotherRun(file, plan.SnapshotId, what, where));
        }

        return new KeptPlan(file, kept);
    }

    /// <summary>The subtrees a run asks, whichever way it spelled them.</summary>
    private static HashSet<string> PathsOf(IReadOnlyList<string>? paths, string? path) =>
        new(paths is { Count: > 0 } ? paths : path is { Length: > 0 } ? [path] : [], StringComparer.Ordinal);

    /// <summary>Whether a kept plan's destination is the one asked, as typed or as the full path it names here.</summary>
    private static bool SamePlace(string? kept, string asked)
    {
        if (kept is not { Length: > 0 })
        {
            return false;
        }

        if (string.Equals(kept, asked, StringComparison.Ordinal))
        {
            return true;
        }

        try
        {
            return string.Equals(
                Path.GetFullPath(kept), Path.GetFullPath(asked),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>
    /// A destination whose store holds an object of the replica's own only in
    /// an archival tier (contract 1.70, FR-DEST-020): nothing restores from
    /// there until it is rehydrated, and what a lifecycle rule must leave
    /// served. Null where none is named, and from a service before 1.70.
    /// </summary>
    /// <remarks>
    /// A line of its own under the row rather than a token on it, because the
    /// row's state stays in sync: the copy did land, and only a restore finds
    /// it cannot be opened.
    /// </remarks>
    internal static string? DescribeArchivedMetadata(DestinationStatusDescriptor row)
    {
        ThrowHelper.ThrowIfNull(row);
        if (row.ArchivedMetadata is not { } key)
        {
            return null;
        }

        return row.ArchivedMetadataSince is { } since
            ? Strings.FormatCliApplication_StatusArchivedSince(
                DateTimeOffset.FromUnixTimeMilliseconds((long)since).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), key)
            : Strings.FormatCliApplication_StatusArchived(key);
    }

    /// <summary>
    /// Where a destination's proof of new backups stands (contract 1.91,
    /// FR-VER-003, ADR-0199 Amendment 2): the backup it was last proven
    /// through, and the backup whose proof is under way with how many of its
    /// blobs are proven of how many it needs. Null where the row reports
    /// neither, and from a service before 1.91.
    /// </summary>
    /// <remarks>
    /// A line of its own under the row, because the proof answers whether
    /// each new backup was found whole where it landed, which the row's
    /// sampled verification does not. A proof under way is said as progress.
    /// </remarks>
    internal static string? DescribeNewBackupProof(DestinationStatusDescriptor row)
    {
        ThrowHelper.ThrowIfNull(row);
        if (row.NewBackupProof is not { } proof)
        {
            return null;
        }

        var through = proof.ProvenSnapshotId is { } proven
            ? Strings.FormatCliApplication_ProofProvenThrough(BackupName(proven, proof.ProvenCapturedAt))
            : null;
        if (proof.ProvingSnapshotId is not { } proving)
        {
            return through;
        }

        var standing = through ?? Strings.CliApplication_ProofNoneProvenHere;
        var name = BackupName(proving, proof.ProvingCapturedAt);

        // A failed proof is said as a failure, never as a proof under way
        // (contract 1.92): which backup, at which blob, and what still stands.
        if (proof.FailedBlob is { } failed)
        {
            return proof is { BlobsProven: { } provenSoFar, BlobsLeft: { } remaining }
                ? Strings.FormatCliApplication_ProofFailedCounted(
                    name, failed, OperationGateway.Count(provenSoFar), OperationGateway.Count(provenSoFar + remaining), standing)
                : Strings.FormatCliApplication_ProofFailed(name, failed, standing);
        }

        if (proof is not { BlobsProven: { } done, BlobsLeft: { } left })
        {
            return Strings.FormatCliApplication_ProvingUnderWay(name, standing);
        }

        // At least so many more passes at the destination's share (contract
        // 1.95); nothing where none is left to count.
        var proved = OperationGateway.Count(done);
        var needed = OperationGateway.Count(done + left);
        return proof.PassesLeft switch
        {
            1 => Strings.FormatCliApplication_ProvingCountedOnePass(name, proved, needed, standing),
            { } count and > 0 => Strings.FormatCliApplication_ProvingCountedPasses(name, proved, needed, OperationGateway.Count(count), standing),
            _ => Strings.FormatCliApplication_ProvingCounted(name, proved, needed, standing),
        };

    }

    /// <summary>
    /// A backup as the proof's lines name it: by when it was taken, to the
    /// minute, or by its identity where the service could not date it.
    /// </summary>
    /// <param name="id">The backup's identity, hex.</param>
    /// <param name="capturedAt">When it was taken, Unix milliseconds, where known.</param>
    internal static string BackupName(string id, ulong? capturedAt) => capturedAt is { } at
        ? Strings.FormatCliApplication_BackupDated(
            DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Min(at, long.MaxValue)).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))
        : Strings.FormatCliApplication_BackupUndated(id);

    /// <summary>
    /// When the set was last walked in full (contract 1.82, FR-SNP-012), to
    /// the minute, or nothing for a set whose backups ask no change journal,
    /// every one of which walks in full, and from an older service.
    /// </summary>
    internal static string DescribeFullWalk(BackupSetStatusDescriptor set) =>
        set.LastFullWalkAt is { } walked
            ? Strings.FormatCliApplication_TokenFullWalk(TokenMinute(walked))
            : string.Empty;

    /// <summary>
    /// When the set's next full walk falls due (contract 1.99, FR-SNP-012), to
    /// the minute; that it is due, once that time has come by the status's
    /// own clock, so the next backup walks in full; or nothing where the
    /// service reports none.
    /// </summary>
    internal static string DescribeNextFullWalk(BackupSetStatusDescriptor set, ulong observedAt) =>
        set.NextFullWalkAt switch
        {
            null => string.Empty,
            { } due when due <= observedAt => Strings.CliApplication_TokenFullWalkDue,
            { } due => Strings.FormatCliApplication_TokenNextFullWalk(TokenMinute(due)),
        };

    /// <summary>
    /// How many changed files the set's next backup will take (contract 1.83,
    /// FR-SNP-013), or that it will walk in full; nothing for a set whose
    /// backups ask no change journal, before the first count, and from an
    /// older service.
    /// </summary>
    internal static string DescribePending(BackupSetStatusDescriptor set) => set.PendingChanges switch
    {
        null => string.Empty,
        { Files: { } files } => Strings.FormatCliApplication_TokenWaiting(files.ToString(CultureInfo.InvariantCulture)),
        _ => Strings.CliApplication_TokenWaitingFullWalk,
    };

    /// <summary>
    /// How many of the changed files waiting are online-only ones the next
    /// backup must fetch (contract 1.86, ADR-0192 Amendment 2): nothing where
    /// none must, where nothing was counted, and from an older service.
    /// </summary>
    internal static string DescribeToFetch(BackupSetStatusDescriptor set) => set.PendingChanges is { FilesToFetch: > 0 and var files }
        ? Strings.FormatCliApplication_TokenToFetch(files.ToString(CultureInfo.InvariantCulture))
        : string.Empty;

    /// <summary>
    /// The not-fetched token on a set's line (FR-SNP-014, contract 1.84): how
    /// many online-only files its last backup could not fetch, or nothing
    /// where it fetched every one, though it missed folders.
    /// </summary>
    internal static string DescribeNotFetched(BackupSetStatusDescriptor set) => set.NotFetched is { Files: > 0 } missed
        ? Strings.FormatCliApplication_TokenNotFetched(missed.Files.ToString(CultureInfo.InvariantCulture))
        : string.Empty;

    /// <summary>
    /// The not-listed token on a set's line (FR-SNP-014, contract 1.90): how
    /// many folders their provider holds its last backup could not list, or
    /// nothing where it listed every one and from an older service.
    /// </summary>
    internal static string DescribeNotListed(BackupSetStatusDescriptor set) => set.NotFetched is { Folders: > 0 and var folders }
        ? Strings.FormatCliApplication_TokenNotListed(folders.ToString(CultureInfo.InvariantCulture))
        : string.Empty;

    /// <summary>
    /// The token of a set that leaves its online-only files to their cloud
    /// provider (FR-SNP-015, contract 1.89), or nothing for one that fetches
    /// them and from an older service.
    /// </summary>
    internal static string DescribeLeavesOnlineOnly(BackupSetStatusDescriptor set) =>
        set.LeavesOnlineOnly == true ? Strings.CliApplication_TokenLeftToProvider : string.Empty;

    /// <summary>
    /// The token of a set that asks that its backups capture through a volume
    /// snapshot (FR-SNP-018, contract 1.113), or nothing for one that does not
    /// ask and from an older service.
    /// </summary>
    internal static string DescribeCapturesThroughVolumeSnapshot(BackupSetStatusDescriptor set) =>
        set.CapturesThroughVolumeSnapshot == true ? Strings.CliApplication_TokenVolumeSnapshot : string.Empty;

    /// <summary>
    /// The token of a set whose last backup read a root live for a reason
    /// (FR-SNP-018, contract 1.113), or nothing where it gave none and from an
    /// older service. The reasons are <see cref="ReadLiveLines"/>.
    /// </summary>
    internal static string DescribeReadLive(BackupSetStatusDescriptor set) =>
        set.ReadLiveBecause is { Count: > 0 } ? Strings.CliApplication_TokenReadLive : string.Empty;

    /// <summary>
    /// Each reason the set's last backup read a root live, as a line printed
    /// beneath the set's own, in the service's words and order.
    /// </summary>
    internal static IReadOnlyList<string> ReadLiveLines(BackupSetStatusDescriptor set) =>
        [.. (set.ReadLiveBecause ?? []).Select(Strings.FormatCliApplication_StatusReadLive)];

    private static string SweepToken(DeepSweepDescriptor? sweep) => sweep switch
    {
        null => string.Empty,
        { Stalls: > 0 } => Strings.CliApplication_TokenSweepStalled,
        { CircuitClosedAt: { } partial, CircuitArchived: > 0 } => Strings.FormatCliApplication_TokenSweepPartial(TokenDay(partial)),
        { CircuitClosedAt: { } closed } => Strings.FormatCliApplication_TokenSweepClosed(TokenDay(closed)),
        { LastReadAt: not null } => Strings.CliApplication_TokenSweepUnderWay,
        { IntervalDays: null } => Strings.CliApplication_TokenSweepManual,
        _ => Strings.CliApplication_TokenSweepNever,
    };

    /// <summary>The day a token names, as every culture writes it in a token: year, month, day.</summary>
    private static string TokenDay(ulong unixMilliseconds) =>
        DateTimeOffset.FromUnixTimeMilliseconds((long)unixMilliseconds).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The minute a token names, in UTC, written as the day is, with the time after a T.</summary>
    private static string TokenMinute(ulong unixMilliseconds) =>
        DateTimeOffset.FromUnixTimeMilliseconds((long)unixMilliseconds).ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);
}
