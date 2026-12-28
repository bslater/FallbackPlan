using Bodu;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Recovery.Resources;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Descriptor;
using FallbackPlan.Repository.Format.Lifecycle;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;

namespace FallbackPlan.Recovery;

/// <summary>One listed snapshot, as the recovery tool sees it.</summary>
public sealed record RecoveredSnapshot(SnapshotManifest Manifest, bool SignatureVerified);

/// <summary>What one tree restore did.</summary>
/// <param name="Restored">The files restored.</param>
/// <param name="Failed">The entries that failed.</param>
/// <param name="Skipped">The entries of a kind only the full client makes.</param>
/// <param name="Notes">What the run could not do, entry by entry.</param>
/// <param name="NotApplied">
/// Each captured attribute that some restored files and folders did not get
/// back, with how many, in the receipt's words and its order (ADR-0150).
/// </param>
public sealed record RecoveryRestoreReport(
    int Restored, int Failed, int Skipped, IReadOnlyList<RecoveryNote> Notes, IReadOnlyList<RecoveryNotApplied> NotApplied)
{
    /// <summary>
    /// What <see cref="NotApplied"/> says, as the operator's terminal shows
    /// it, or null when every restored file and folder got back all that was
    /// captured with it.
    /// </summary>
    public string? DescribeNotApplied() => NotApplied.Count == 0
        ? null
        : Strings.FormatRecoverySession_MetadataNotApplied(string.Join(", ", NotApplied.Select(entry =>
            Strings.FormatRecoverySession_NotAppliedTo(entry.Attribute, entry.Items.ToString(CultureInfo.InvariantCulture)))));

    /// <summary>The most items <see cref="NotAppliedTo"/> names for one attribute.</summary>
    public const int MostNamed = 10_000;

    /// <summary>
    /// The items that did not get back each attribute of
    /// <see cref="NotApplied"/>, as the snapshot names them, in the order the
    /// tool settled them, at most <see cref="MostNamed"/> of each
    /// (ADR-0150 Amendment 1).
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> NotAppliedTo { get; init; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

    /// <summary>
    /// The items <see cref="NotAppliedTo"/> names, as the operator's terminal
    /// shows them: a line for each attribute, in <see cref="NotApplied"/>'s
    /// order, naming the first <paramref name="shown"/> and how many more.
    /// </summary>
    /// <param name="shown">How many items a line names.</param>
    public IReadOnlyList<string> DescribeNotAppliedTo(int shown = 20) =>
    [
        .. NotApplied
            .Where(entry => NotAppliedTo.ContainsKey(entry.Attribute))
            .Select(entry =>
            {
                var named = NotAppliedTo[entry.Attribute];
                var more = entry.Items - Math.Min(shown, named.Count);
                var items = string.Join(", ", named.Take(shown));
                return more > 0
                    ? "  " + Strings.FormatRecoverySession_NamedAndMore(entry.Attribute, items, more.ToString(CultureInfo.InvariantCulture))
                    : $"  {entry.Attribute}: {items}";
            }),
    ];
}

/// <summary>One captured attribute some restored items did not get back.</summary>
/// <param name="Attribute">The attribute, by the receipt's name for it.</param>
/// <param name="Items">How many restored files and folders did not get it back.</param>
public sealed record RecoveryNotApplied(string Attribute, int Items);

/// <summary>
/// The last line of defence (architecture 08 §5; FR-DRL-001; ADR-0060):
/// opens a repository from the passphrase and the archive alone — no state
/// directory, no catalogue, no engine, no kit — and restores from recovery
/// footers alone. The archive's descriptor supplies the KDF salt and
/// parameters and the sealing public key that proves the passphrase;
/// everything else is read from the store.
/// </summary>
public sealed class RecoverySession : IDisposable
{
    private readonly IObjectStore _store;
    private readonly RepositoryWriteCredential _credential;
    private readonly ObjectIdDeriver _objectIdDeriver;
    private readonly RepositoryReadAuthority? _authority;
    private readonly SealedContentKeyOpener? _sealedContentKeyOpener;
    private readonly List<BlobReader> _readers = [];
    private readonly Dictionary<ObjectId, (BlobReader Reader, RecordTableEntry Entry)> _records = [];

    /// <summary>
    /// How many bytes of a blob one run of the walk's records may span: a
    /// record that would take it further is left for a run of its own
    /// (ADR-0254). Zero reads each record alone.
    /// </summary>
    internal int ManifestRunBytes { get; set; } = 1024 * 1024;

    /// <summary>
    /// How many of the records the walk reads next a run looks at, so a walk
    /// whose records lie in many blobs costs each read no more than that.
    /// </summary>
    private const int ManifestRunLookahead = 1024;

    // The one run of a blob the walk holds: what its next reads are served
    // from while it covers them. One at a time, so what the tool holds of a
    // folder is a window, never the folder (NFR-PERF-001).
    private (BlobReader Reader, BlobRun Run)? _held;

    // The one run of a blob's content the walk holds, apart from the run of
    // its records, so a file's content and the manifests after it are each
    // read from a run of their own (ADR-0255).
    private (BlobReader Reader, BlobRun Run)? _heldContent;

    /// <summary>
    /// How many bytes of a blob one run of a file's content may span: a
    /// segment that would take it further is left for a run of its own
    /// (ADR-0255). Zero reads each segment alone.
    /// </summary>
    internal int ContentRunBytes { get; set; } = 8 * 1024 * 1024;

    /// <summary>
    /// The widest gap between the segments a run of content covers: a segment
    /// further than this from the run is left for a run of its own (ADR-0255).
    /// </summary>
    internal int ContentRunBridgeBytes { get; set; } = 1024 * 1024;

    private RecoverySession(
        IObjectStore store, RepositoryId repositoryId, RepositoryWriteCredential credential, RepositoryReadAuthority? authority = null)
    {
        _store = store;
        RepositoryId = repositoryId;
        _credential = credential;
        _objectIdDeriver = new ObjectIdDeriver(credential.ContentIdKey.ToArray());
        _authority = authority;

        if (authority is not null)
        {
            _sealedContentKeyOpener = new SealedContentKeyOpener(authority.SealingPrivateKey, RepositoryId);
        }
    }

    /// <summary>The repository identity the archive's descriptor names.</summary>
    public RepositoryId RepositoryId { get; }

    /// <summary>
    /// The descriptor object every repository publishes at its root
    /// (repository-format 01 §6).
    /// </summary>
    /// <remarks>
    /// Named here rather than taken from <c>RepositoryLifecycle</c>: the
    /// recovery tool's dependency closure is deliberately
    /// format/crypto/packing/storage only, so it reads the descriptor with
    /// the format codec and does not reach the engine to learn a filename.
    /// </remarks>
    private static readonly ObjectKey DescriptorKey = ObjectKey.Parse("repository-format");

    /// <summary>
    /// Opens a session from the passphrase and the archive
    /// ([ADR-0060](../../docs/adr/0060-the-passphrase-is-the-recovery-credential.md);
    /// FR-DRL-001).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Everything the derivation needs is in the archive's own descriptor,
    /// which is unencrypted by design: the KDF salt and parameters, the
    /// sealing public key that proves the passphrase reproduced the root,
    /// and the repository id — load-bearing, because it is associated data
    /// for every record and every sealed blob. So one passphrase opens every
    /// archive it wrote, from wherever that archive is now.
    /// </para>
    /// <para>
    /// There are exactly two refusals. The passphrase does not reproduce
    /// this archive's sealing public key — a wrong passphrase, or another
    /// installation's archive, deliberately indistinguishable
    /// (<see cref="KeyUnwrapFailedException"/>). Or the path does not hold an
    /// archive at all, which is a different thing to tell a person than
    /// "wrong passphrase" (<see cref="RecoveryFailureException"/>).
    /// </para>
    /// </remarks>
    /// <param name="passphrase">The installation's passphrase.</param>
    /// <param name="store">The archive to open.</param>
    /// <param name="cancellationToken">Abandons the descriptor read.</param>
    /// <returns>The opened session.</returns>
    /// <exception cref="KeyUnwrapFailedException">The passphrase does not reproduce this archive's keys.</exception>
    /// <exception cref="RecoveryFailureException">The store has no readable descriptor.</exception>
    public static ValueTask<RecoverySession> OpenAsync(
        Passphrase passphrase, IObjectStore store, CancellationToken cancellationToken) =>
        OpenAsync(passphrase, store, run: null, cancellationToken);

    /// <summary>
    /// Opens a session, recording into <paramref name="run"/> what the
    /// descriptor said and whether the passphrase reproduced the keys — before
    /// either refusal is thrown, because a run that stops there is the one its
    /// diagnostic bundle most needs to describe (ADR-0082).
    /// </summary>
    internal static async ValueTask<RecoverySession> OpenAsync(
        Passphrase passphrase, IObjectStore store, RecoveryRun? run, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(passphrase);
        ThrowHelper.ThrowIfNull(store);

        if (run is not null)
        {
            run.Stage = RecoveryStage.Descriptor;
        }

        var descriptor = await ReadDescriptorAsync(store, run, cancellationToken).ConfigureAwait(false);

        if (run is not null)
        {
            run.Stage = RecoveryStage.Passphrase;
        }

        if (!WriteOnlyDerivation.TryDeriveVerified(
            passphrase, descriptor.KdfParameters, descriptor.KdfSalt.Span, descriptor.SealingPublicKey.Span,
            out var authority))
        {
            if (run is not null)
            {
                run.Passphrase = PassphraseOutcome.Refused;
            }

            throw new KeyUnwrapFailedException(Resources.Strings.RecoverySession_PassphraseDoesNotReproduce);
        }

        if (run is not null)
        {
            run.Passphrase = PassphraseOutcome.Reproduced;
        }

        try
        {
            var session = new RecoverySession(store, descriptor.RepositoryId, authority!.Credential.Clone(), authority)
            {
                FormatVersion = descriptor.FormatVersion,
                EffectiveFormatVersion = await ReadEffectiveFormatAsync(
                    store, descriptor, authority.Credential, cancellationToken).ConfigureAwait(false),
            };
            if (run is not null)
            {
                run.EffectiveFormatVersion = session.EffectiveFormatVersion;
            }

            return session;
        }
        catch
        {
            authority!.Dispose();
            throw;
        }
    }

    /// <summary>The archive's format version, from its descriptor — what it was <em>created</em> at.</summary>
    public int FormatVersion { get; private init; }

    /// <summary>
    /// The format version the archive's owner writes now (specification
    /// 11 §5.1): the descriptor's, or higher when a signed upgrade record
    /// says so. It changes nothing about how this tool reads — every blob
    /// declares its own container in its envelope — but it is what a person
    /// staring at a damaged archive needs told, and a line that said 2 over
    /// format-3 blobs would be read at the worst possible moment.
    /// </summary>
    public int EffectiveFormatVersion { get; private init; }

    /// <summary>
    /// Reads the upgrade records beside the descriptor and answers the
    /// effective version. The listing is here and the decision is in
    /// <see cref="FormatUpgradeRecordCodec.EffectiveVersion"/>, because this
    /// tool's dependency closure deliberately stops short of the engine and
    /// what must not differ between the two is which records count.
    /// </summary>
    private static async ValueTask<ushort> ReadEffectiveFormatAsync(
        IObjectStore store,
        RepositoryDescriptor descriptor,
        RepositoryWriteCredential credential,
        CancellationToken cancellationToken)
    {
        var records = new List<ReadOnlyMemory<byte>>();

        await foreach (var entry in store
            .ListAsync(ObjectPrefix.Parse(FormatUpgradeRecordCodec.KeyPrefix), ListOptions.Default, cancellationToken)
            .ConfigureAwait(false))
        {
            using var read = await store.OpenReadAsync(entry.Key, range: null, cancellationToken)
                .ConfigureAwait(false);
            if (read.Outcome != OpenReadOutcome.Found)
            {
                continue;
            }

            using var memory = new MemoryStream();
            await read.Content!.CopyToAsync(memory, cancellationToken).ConfigureAwait(false);
            records.Add(memory.ToArray());
        }

        if (records.Count == 0)
        {
            return descriptor.FormatVersion;
        }

        using var signer = RepositorySigner.Create(credential, KeyGeneration.Zero);
        return FormatUpgradeRecordCodec.EffectiveVersion(
            descriptor.FormatVersion,
            records,
            decoded => signer.Verify(decoded.SignedBytes.Span, decoded.Signature.Span));
    }

    /// <summary>Reads and parses the archive's descriptor, recording what it said into <paramref name="run"/>.</summary>
    private static async ValueTask<RepositoryDescriptor> ReadDescriptorAsync(
        IObjectStore store, RecoveryRun? run, CancellationToken cancellationToken)
    {
        using var read = await store.OpenReadAsync(DescriptorKey, range: null, cancellationToken)
            .ConfigureAwait(false);

        if (read.Outcome != OpenReadOutcome.Found)
        {
            if (run is not null)
            {
                run.Descriptor = DescriptorOutcome.Missing;
            }

            throw new RecoveryFailureException(Resources.Strings.RecoverySession_ArchiveHasNoDescriptor);
        }

        using var memory = new MemoryStream();
        await read.Content!.CopyToAsync(memory, cancellationToken).ConfigureAwait(false);

        // Every non-Ok outcome is the same answer here — this is not an
        // archive this passphrase can open — but the tool still says which,
        // because "not a repository" and "digest does not verify" send an
        // operator to completely different places.
        var parsed = RepositoryDescriptorCodec.Parse(memory.ToArray());
        if (run is not null)
        {
            switch (parsed)
            {
                case DescriptorParseResult.Ok ok:
                    run.Read(ok.Descriptor);
                    break;
                case DescriptorParseResult.UnsupportedRequiredFeatures unsupported:
                    run.Descriptor = DescriptorOutcome.UnsupportedFeatures;
                    run.UnsupportedFeatures = unsupported.Features;
                    break;
                default:
                    run.Descriptor = parsed switch
                    {
                        DescriptorParseResult.NotARepository => DescriptorOutcome.NotARepository,
                        DescriptorParseResult.IntegrityFailure => DescriptorOutcome.IntegrityFailure,
                        _ => DescriptorOutcome.FormatViolation,
                    };
                    break;
            }
        }

        return parsed switch
        {
            DescriptorParseResult.Ok ok => ok.Descriptor,
            DescriptorParseResult.NotARepository =>
                throw new RecoveryFailureException(Resources.Strings.RecoverySession_ArchiveHasNoDescriptor),
            DescriptorParseResult.IntegrityFailure =>
                throw new RecoveryFailureException(Resources.Strings.RecoverySession_ArchiveDescriptorDoesNotRead),
            DescriptorParseResult.FormatViolation violation =>
                throw new RecoveryFailureException(violation.Message),
            // Named, because this is the one place a person reads the answer
            // under pressure: a newer format's feature is a reason to update
            // the tool, and "does not read" would send them to check the disk.
            DescriptorParseResult.UnsupportedRequiredFeatures unsupported =>
                throw new RecoveryFailureException(
                    Resources.Strings.FormatRecoverySession_ArchiveRequiresUnimplementedFeatures(
                        string.Join(", ", unsupported.Features.Select(feature => $"0x{feature:x4}")))),
            var other =>
                throw new RecoveryFailureException(
                    Resources.Strings.FormatRecoverySession_ArchiveDescriptorReadAsAnother(other.GetType().Name)),
        };
    }

    /// <summary>
    /// Opens every blob through its recovery footer and indexes records by
    /// object identifier — the index-free read path (specification 05 §4).
    /// A damaged blob is skipped with a note; corruption is local (04 §7).
    /// Eight blobs are opened at once and each is admitted in the order the
    /// store lists it, as a repository reader's full load admits them
    /// (ADR-0242 Amendment 1).
    /// </summary>
    public async ValueTask<(int Blobs, IReadOnlyList<RecoveryNote> Notes)> LoadBlobsAsync(CancellationToken cancellationToken)
    {
        var notes = new List<RecoveryNote>();
        var blobs = 0;

        // Admitted in listing order whatever order the opens come back in:
        // a record two blobs hold is restored from the first admitted.
        await foreach (var (reader, skipped) in ListingReadAhead.FetchAsync(
            _store.ListAsync(ObjectPrefix.Parse("blobs/"), ListOptions.Default, cancellationToken),
            OpenListedAsync,
            ListingReadAhead.DefaultInFlight,
            opened => opened.Reader?.Dispose(),
            cancellationToken).ConfigureAwait(false))
        {
            if (reader is null)
            {
                notes.Add(skipped!);
                continue;
            }

            blobs++;
            _readers.Add(reader);
            foreach (var record in reader.RecordTable)
            {
                _records.TryAdd(record.ObjectId, (reader, record));
            }
        }

        return (blobs, notes);
    }

    private async Task<(BlobReader? Reader, RecoveryNote? Skipped)> OpenListedAsync(
        ObjectEntry entry, CancellationToken cancellationToken)
    {
        try
        {
            return (await BlobReader.OpenAsync(
                _store, entry.Key, entry.Length, RepositoryId, DeriveClassKey, _objectIdDeriver, cancellationToken,
                _sealedContentKeyOpener)
                .ConfigureAwait(false), null);
        }
        catch (BlobFormatException exception)
        {
            return (null, new RecoveryNote(RecoveryNoteKind.BlobSkipped, Blob: entry.Key, Detail: exception.Message));
        }
    }

    /// <summary>
    /// Lists every discoverable snapshot with its signature verdict, newest
    /// first by its own capture time and then by identifier. Eight are read
    /// at once (ADR-0242 Amendment 1).
    /// </summary>
    /// <remarks>
    /// Sorted here rather than taken from the store: a store lists keys in
    /// ordinal order, and a snapshot's key is its device id and snapshot id,
    /// both random. The first line of this listing is what a person reads
    /// under pressure and what the operator drill restores by machine, so it
    /// has to be the newest by contract and not by the toss of two
    /// identifiers.
    /// </remarks>
    public async ValueTask<IReadOnlyList<RecoveredSnapshot>> ListSnapshotsAsync(CancellationToken cancellationToken)
    {
        var snapshots = new List<RecoveredSnapshot>();

        await foreach (var (_, content) in ListingReadAhead.ReadAsync(
            _store, ObjectPrefix.Parse("snapshots/"), ListingReadAhead.DefaultInFlight, cancellationToken)
            .ConfigureAwait(false))
        {
            if (content is not { } bytes)
            {
                continue;
            }

            var record = StandaloneRecordFraming.Parse(bytes);
            var metadataKey = _credential.DeriveMetadataKey(record.KeyGeneration);
            try
            {
                if (!StandaloneRecordCipher.TryOpen(record, RepositoryId, metadataKey, out var plaintext))
                {
                    continue;
                }

                var decoded = SnapshotManifestCodec.Decode(plaintext);
                bool verified;
                using (var signer = RepositorySigner.Create(
                    _credential, new KeyGeneration((uint)decoded.Manifest.PublicationGeneration)))
                {
                    verified = signer.Verify(decoded.SignedBytes.Span, decoded.Signature.Span);
                }

                snapshots.Add(new RecoveredSnapshot(decoded.Manifest, verified));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(metadataKey);
            }
        }

        snapshots.Sort(static (left, right) =>
        {
            var byTime = right.Manifest.CaptureCompletedAt.CompareTo(left.Manifest.CaptureCompletedAt);
            return byTime != 0
                ? byTime
                : left.Manifest.SnapshotId.Span.SequenceCompareTo(right.Manifest.SnapshotId.Span);
        });
        return snapshots;
    }

    /// <summary>
    /// Restores a snapshot's tree under <paramref name="outputDirectory"/>.
    /// Every file spools privately, verifies each segment's implied content
    /// identifier and the whole-file hash — sparse zeroes included — and
    /// reaches its destination only when everything verified (FR-RST-005).
    /// A symlink is made a link where links can be made without a privilege
    /// (ADR-0155); elsewhere it, and every special, is counted as skipped
    /// with a note, never silently dropped. A write the output refuses at
    /// an entry's name fails that entry alone, with a note.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What is restored is given back the metadata captured with it, through
    /// the executor's writer and by its rule (ADR-0150): for this platform,
    /// as the account the tool runs as, and with no claim to have captured
    /// it, since the tool has no installation to compare the snapshot's
    /// device with. So a Linux ACL that names accounts by number is written
    /// translated by the names the manifest holding its entry gives them, a
    /// folder's own by its head's, where each is an account or group of its
    /// own here, and held back otherwise (ADR-0234 §3 and §4). So is a
    /// Windows security descriptor naming an account this machine does not
    /// know, by the same names, where each is an account of its own sort
    /// here. A file's goes on once its content has landed. A folder's goes
    /// on once nothing more will land in it, deepest folder first, and only
    /// onto a folder the tool made that still stands where it made it
    /// (ADR-0086). A run that stops part way settles the folders it made.
    /// </para>
    /// <para>
    /// Flags go on as the executor's do (ADR-0180 Amendment 5): a file's and
    /// a link's once the whole tree has landed, because an immutable or
    /// append-only file takes no further name and an immutable one no
    /// further write, a hard-link group's file once under its first name,
    /// and a folder's last in its settle. Each is set only onto what still
    /// stands where it landed, reached through folders the tool made. A run
    /// that stops part way sets none. Each item notes the flags that did not
    /// land.
    /// </para>
    /// <para>
    /// The output folder is the person's choice and keeps its own, as a
    /// folder already in the output does. A write the target refuses leaves
    /// that attribute not applied and never fails the entry; the report
    /// counts each attribute not applied.
    /// </para>
    /// </remarks>
    public ValueTask<RecoveryRestoreReport> RestoreTreeAsync(
        ObjectId rootTree, string outputDirectory, CancellationToken cancellationToken) =>
        RestoreTreeAsync(rootTree, outputDirectory, makeLink: null, streams: null, cancellationToken);

    /// <summary>
    /// Restores a snapshot's tree under <paramref name="outputDirectory"/>,
    /// as <see cref="RestoreTreeAsync(ObjectId, string, CancellationToken)"/>
    /// does, giving a hard-link group's later names through
    /// <paramref name="makeLink"/>.
    /// </summary>
    /// <param name="rootTree">The snapshot's root tree.</param>
    /// <param name="outputDirectory">Where the tree is restored.</param>
    /// <param name="makeLink">
    /// Gives an existing file a further name, and says whether it did:
    /// <see cref="HardLinks.TryCreate"/> where null. A test stands in for an
    /// output that keeps no links.
    /// </param>
    /// <param name="cancellationToken">Stops the run.</param>
    public ValueTask<RecoveryRestoreReport> RestoreTreeAsync(
        ObjectId rootTree, string outputDirectory, Func<string, string, bool>? makeLink, CancellationToken cancellationToken) =>
        RestoreTreeAsync(rootTree, outputDirectory, makeLink, streams: null, cancellationToken);

    /// <summary>
    /// Restores a snapshot's tree under <paramref name="outputDirectory"/>,
    /// as <see cref="RestoreTreeAsync(ObjectId, string, Func{string, string, bool}?, CancellationToken)"/>
    /// does, writing each file's alternate streams back through
    /// <paramref name="streams"/>.
    /// </summary>
    /// <param name="rootTree">The snapshot's root tree.</param>
    /// <param name="outputDirectory">Where the tree is restored.</param>
    /// <param name="makeLink">Gives an existing file a further name: <see cref="HardLinks.TryCreate"/> where null.</param>
    /// <param name="streams">
    /// Writes a file's alternate streams: where null, in the form the
    /// platform keeps them in, as streams on Windows and as attributes of
    /// the same names on Linux and macOS
    /// (<see cref="AlternateStreams.WriteBackOnThisPlatformAsync"/>). A test
    /// stands in for a platform that keeps streams.
    /// </param>
    /// <param name="cancellationToken">Stops the run.</param>
    public ValueTask<RecoveryRestoreReport> RestoreTreeAsync(
        ObjectId rootTree,
        string outputDirectory,
        Func<string, string, bool>? makeLink,
        IAlternateStreams? streams,
        CancellationToken cancellationToken) =>
        RestoreTreeAsync(rootTree, outputDirectory, makeLink, streams, junctions: null, cancellationToken);

    /// <summary>
    /// Restores a snapshot's tree under <paramref name="outputDirectory"/>,
    /// as <see cref="RestoreTreeAsync(ObjectId, string, Func{string, string, bool}?, IAlternateStreams?, CancellationToken)"/>
    /// does, making each junction through <paramref name="junctions"/>.
    /// </summary>
    /// <remarks>
    /// A link captured as a Windows junction (<see cref="MountPoints.IsJunction"/>)
    /// is made a junction where a junction maker is given or the platform
    /// makes one, as the executor makes it (ADR-0183 Amendment 3). One the
    /// maker refuses fails alone, noted in its words. Where none is made, it
    /// is made a symbolic link to the same path, as before, and noted so.
    /// </remarks>
    /// <param name="rootTree">The snapshot's root tree.</param>
    /// <param name="outputDirectory">Where the tree is restored.</param>
    /// <param name="makeLink">Gives an existing file a further name: <see cref="HardLinks.TryCreate"/> where null.</param>
    /// <param name="streams">Writes a file's alternate streams: in the form the platform keeps them in where null.</param>
    /// <param name="junctions">
    /// Makes a junction: the platform's calls where null, on Windows, which
    /// alone makes one. A test stands in for a platform that makes them.
    /// </param>
    /// <param name="cancellationToken">Stops the run.</param>
    public ValueTask<RecoveryRestoreReport> RestoreTreeAsync(
        ObjectId rootTree,
        string outputDirectory,
        Func<string, string, bool>? makeLink,
        IAlternateStreams? streams,
        IMountPoints? junctions,
        CancellationToken cancellationToken) =>
        RestoreTreeAsync(rootTree, outputDirectory, makeLink, streams, junctions, mayMakeSymbolicLinks: null, cancellationToken);

    /// <summary>
    /// Restores a snapshot's tree under <paramref name="outputDirectory"/>,
    /// as <see cref="RestoreTreeAsync(ObjectId, string, Func{string, string, bool}?, IAlternateStreams?, IMountPoints?, CancellationToken)"/>
    /// does, making a symbolic link only where
    /// <paramref name="mayMakeSymbolicLinks"/> says the account may.
    /// </summary>
    /// <remarks>
    /// A junction needs no privilege, so one is made wherever a junction
    /// maker is to hand, whether or not the account may make a symbolic link
    /// (ADR-0183 Amendment 5). Where it may not, a symbolic link is skipped,
    /// as is a junction no maker can make, since a symbolic link to its path
    /// is what the account may not make.
    /// </remarks>
    /// <param name="rootTree">The snapshot's root tree.</param>
    /// <param name="outputDirectory">Where the tree is restored.</param>
    /// <param name="makeLink">Gives an existing file a further name: <see cref="HardLinks.TryCreate"/> where null.</param>
    /// <param name="streams">Writes a file's alternate streams: in the form the platform keeps them in where null.</param>
    /// <param name="junctions">Makes a junction: the platform's calls where null, on Windows, which alone makes one.</param>
    /// <param name="mayMakeSymbolicLinks">
    /// Whether the account may make a symbolic link:
    /// <see cref="SymbolicLinks.CanCreate"/> where null. A test stands in for
    /// an account that may not, which no account on Linux or macOS is.
    /// </param>
    /// <param name="cancellationToken">Stops the run.</param>
    public async ValueTask<RecoveryRestoreReport> RestoreTreeAsync(
        ObjectId rootTree,
        string outputDirectory,
        Func<string, string, bool>? makeLink,
        IAlternateStreams? streams,
        IMountPoints? junctions,
        bool? mayMakeSymbolicLinks,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNullOrWhiteSpace(outputDirectory);
        var root = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(root);

        var notes = new List<RecoveryNote>();
        var restored = 0;
        var failed = 0;
        var skipped = 0;
        var target = MetadataTarget.ForLocalPlatform();
        var writer = new MetadataWriter(target);
        var folders = new List<Folder>();
        var notApplied = new Dictionary<string, int>(StringComparer.Ordinal);
        var notAppliedTo = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var link = makeLink ?? HardLinks.TryCreate;
        var junctionMaker = junctions ?? (MountPoints.CanMake ? MountPoints.OfThisPlatform : null);
        var symbolicLinks = mayMakeSymbolicLinks ?? SymbolicLinks.CanCreate;

        // Each hard-link group's first name landed: what a later name must
        // agree on, where it landed, and what it got (ADR-0156).
        var groups = new Dictionary<string, (string Key, string Landing, CapturedMetadata Applied)>(StringComparer.Ordinal);

        // Each name the tool has written a file or a link under, so an output
        // that takes two of the snapshot's names for one is met with what the
        // tool wrote there named (ADR-0170 Amendment 4).
        var landed = new NamesLanded();

        // Each file and link landed with flags, in the order they landed, for
        // the pass that sets them once nothing more lands.
        var flagged = new List<(string Path, string Destination, FileFlagBits Wanted, EntryKind Kind, string? Shares)>();
        var completed = false;

        try
        {
            await WalkAsync(rootTree, string.Empty, folder: null, then: null).ConfigureAwait(false);
            completed = true;
        }
        finally
        {
            (_held, _heldContent) = (null, null);
            if (completed)
            {
                SetFlags();
            }

            foreach (var folder in folders.OrderByDescending(folder => Depth(folder.Path)))
            {
                var settled = !folder.Found && IsStillTheFolderMade(root, folder.Path);
                Count(
                    folder.Path,
                    folder.Captured,
                    settled
                        ? writer.Write(folder.Destination, folder.Values, EntryKind.DirectoryPlaceholder, folder.Names).Applied
                        : CapturedMetadata.None);

                // Its flags last: an immutable folder refuses its own times too.
                if (completed)
                {
                    NoteFlags(
                        folder.Path,
                        folder.Values.FileFlags,
                        settled ? writer.WriteFlags(folder.Destination, folder.Values.FileFlags, EntryKind.DirectoryPlaceholder) : FileFlagBits.None);
                }
            }
        }

        return new RecoveryRestoreReport(
            restored,
            failed,
            skipped,
            notes,
            [
                .. MetadataRules.Vocabulary
                    .Where(entry => notApplied.ContainsKey(entry.Name))
                    .Select(entry => new RecoveryNotApplied(entry.Name, notApplied[entry.Name])),
            ])
        {
            NotAppliedTo = notAppliedTo.ToDictionary(
                entry => entry.Key, IReadOnlyList<string> (entry) => entry.Value, StringComparer.Ordinal),
        };

        void Count(string path, CapturedMetadata captured, CapturedMetadata applied)
        {
            foreach (var name in MetadataRules.NotApplied(captured, applied) ?? [])
            {
                notApplied[name] = notApplied.GetValueOrDefault(name) + 1;
                if (!notAppliedTo.TryGetValue(name, out var named))
                {
                    notAppliedTo[name] = named = [];
                }

                if (named.Count < RecoveryRestoreReport.MostNamed)
                {
                    named.Add(path);
                }
            }
        }

        // A write the output refuses at an entry's name fails that entry
        // alone (ADR-0155). Only the output's own calls go through here: a
        // store's fault is an IOException too, and still ends the run.
        bool Placed(string path, Action write)
        {
            try
            {
                write();
                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                notes.Add(new RecoveryNote(RecoveryNoteKind.WriteFailed, path, Detail: exception.Message));
                return false;
            }
        }

        // folder: where the tool made the folder this tree is, and whether
        // one already stood there; null for the snapshot's root. then: what
        // the walk reads once this folder is done.
        async ValueTask WalkAsync(ObjectId treeId, string prefix, (string Destination, bool Found)? folder, WalkAhead? then)
        {
            ObjectId? next = treeId;
            while (next is { } id)
            {
                var treeBytes = await ReadRecordAsync(
                    id, prefix.Length == 0 ? null : prefix, notes, cancellationToken).ConfigureAwait(false);
                if (treeBytes is null)
                {
                    failed++;
                    return;
                }

                var tree = TreeManifestCodec.Decode(treeBytes);

                // Each manifest names the accounts its own entries' access
                // lists name by number, and the head the folder's own too
                // (specification 06 §5.1), so an entry is translated by the
                // manifest the walk found it in, with no other read.
                var names = FolderAccountNames.Of(tree.AccountNames ?? []);

                // A folder's own metadata rides on the first manifest of its
                // chain. Only what the writer can apply is kept, so a tree of
                // many folders holds no streams, descriptors only where the
                // writer writes them, and names only where its own ACL or
                // descriptor could be translated by them.
                if (id == treeId && folder is { } made)
                {
                    var own = tree.Metadata ?? EntryMetadata.Empty;
                    var kept = own with
                    {
                        WindowsSecurityDescriptor = target.SupportsSecurityDescriptors ? own.WindowsSecurityDescriptor : null,
                        AlternateStreams = [],
                    };
                    folders.Add(new Folder(
                        prefix,
                        made.Destination,
                        made.Found,
                        MetadataRules.Captured(own),
                        kept,
                        MetadataRules.HasTranslatableAcl(own) || writer.NamesUnknownAccount(kept) ? names : FolderAccountNames.None));
                }

                // The name each file here is first written under is the
                // tool's own (ADR-0173). An entry there would be removed when
                // that file spools, after the report had counted it restored
                // (ADR-0152 Amendment 4). Held without regard to case, as a
                // target that folds case holds a name.
                var spools = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in tree.Entries.Where(entry => entry.EntryKind == EntryKind.File))
                {
                    var fileName = Encoding.UTF8.GetString(file.Name.Span);
                    spools.TryAdd(
                        RestorePaths.SpoolName(fileName, "recover"), prefix.Length == 0 ? fileName : prefix + "/" + fileName);
                }

                // The folders this tree makes, which a link made before them
                // may name: Windows makes a folder's link apart from a file's.
                var here = folder?.Destination ?? root;
                var foldersHere = new HashSet<string>(
                    tree.Entries
                        .Where(entry => entry.EntryKind == EntryKind.DirectoryPlaceholder)
                        .Select(entry => Path.GetFullPath(Path.Combine(here, Encoding.UTF8.GetString(entry.Name.Span)))),
                    StringComparer.OrdinalIgnoreCase);

                for (var at = 0; at < tree.Entries.Count; at++)
                {
                    var entry = tree.Entries[at];

                    // What the walk reads after this entry, in the order it
                    // reads it.
                    var after = new WalkAhead(tree, at + 1, then);
                    var name = Encoding.UTF8.GetString(entry.Name.Span);
                    var path = prefix.Length == 0 ? name : prefix + "/" + name;

                    if (spools.TryGetValue(name, out var spooled))
                    {
                        failed++;
                        notes.Add(new RecoveryNote(
                            RecoveryNoteKind.Refused, path, Reason: Strings.FormatRecoverySession_SpoolsHere(spooled)));
                        continue;
                    }

                    // A tree entry's name is repository text, and this session
                    // exists precisely for repositories in the worst state to
                    // trust. Refused per entry, with the subtree it would have
                    // carried; the drill continues.
                    if (!TryPlace(root, path, name, out var destination, out var why))
                    {
                        failed++;
                        notes.Add(new RecoveryNote(RecoveryNoteKind.Refused, path, Reason: why));
                        continue;
                    }

                    if (entry.EntryKind == EntryKind.DirectoryPlaceholder)
                    {
                        var directory = destination;
                        var found = Directory.Exists(directory);
                        if (!Placed(path, () => Directory.CreateDirectory(directory)))
                        {
                            failed++;
                            continue;
                        }

                        await WalkAsync(entry.ObjectId, path, (directory, found), after).ConfigureAwait(false);
                        continue;
                    }

                    var manifestBytes = await ReadRecordAsync(entry.ObjectId, after, path, notes, cancellationToken)
                        .ConfigureAwait(false);
                    if (manifestBytes is null)
                    {
                        failed++;
                        continue;
                    }

                    var manifest = FileVersionManifestCodec.Decode(manifestBytes);

                    // A FIFO is made where the platform makes one; a socket
                    // and a device are only recorded (ADR-0026 §4).
                    var fifo = manifest.EntryKind == EntryKind.Special
                        && SpecialFiles.CanMakeFifos
                        && SpecialFiles.IsFifo(manifest.CaptureDiagnostics);

                    // An output that takes two of the snapshot's names for one
                    // finds the first standing where the second lands. That is
                    // the tool's own file, and it is not replaced: the second
                    // is refused, naming it (ADR-0170 Amendment 4).
                    if ((manifest.EntryKind is EntryKind.File or EntryKind.Symlink || fifo)
                        && landed.TakenForOneAt(path, destination) is { } takenFor)
                    {
                        failed++;
                        notes.Add(new RecoveryNote(
                            RecoveryNoteKind.Refused,
                            path,
                            Reason: Strings.FormatRecoverySession_NameTakenForOne(takenFor)));
                        continue;
                    }

                    // A link is made where the account may make one, as the
                    // executor makes one (ADR-0155; ADR-0181 Amendment 1). A
                    // junction asks no privilege, so a junction maker makes
                    // one whatever the account may (ADR-0183 Amendment 5).
                    if (manifest.EntryKind == EntryKind.Symlink
                        && manifest.LinkTarget is { } linkTarget
                        && Encoding.UTF8.GetString(linkTarget.Span) is var targetText
                        && MountPoints.IsJunction(manifest.LinkForm, manifest.CaptureDiagnostics, targetText) is var junction
                        && (symbolicLinks || (junction && junctionMaker is not null)))
                    {
                        if (MakeLink(manifest, path, destination, targetText, foldersHere, junction ? junctionMaker : null, names))
                        {
                            restored++;
                            landed.Add(path);
                            Flag(manifest, path, destination, EntryKind.Symlink);
                            if (junction && junctionMaker is null)
                            {
                                notes.Add(new RecoveryNote(RecoveryNoteKind.JunctionMadeAsALink, path));
                            }
                        }
                        else
                        {
                            failed++;
                        }

                        continue;
                    }

                    if (fifo)
                    {
                        if (MakeFifo(manifest, path, destination, names))
                        {
                            restored++;
                            landed.Add(path);
                        }
                        else
                        {
                            failed++;
                        }

                        continue;
                    }

                    if (manifest.EntryKind != EntryKind.File)
                    {
                        skipped++;
                        notes.Add(new RecoveryNote(RecoveryNoteKind.SkippedSpecial, path, Outcome: manifest.EntryKind));
                        continue;
                    }

                    // A later name of a group whose first name landed is that
                    // file again, where it agrees with it and the output makes
                    // a link; otherwise it is a file of its own, and says why
                    // (ADR-0156).
                    var (group, key) = GroupOf(manifest);
                    if (group is not null && groups.TryGetValue(group, out var first))
                    {
                        if (!string.Equals(first.Key, key, StringComparison.Ordinal))
                        {
                            notes.Add(new RecoveryNote(
                                RecoveryNoteKind.NotLinked, path, Reason: Strings.RecoverySession_DiffersFromItsGroup));
                        }
                        else if (!Placed(path, () => Clear(destination)))
                        {
                            failed++;
                            continue;
                        }
                        else if (link(first.Landing, destination))
                        {
                            restored++;
                            landed.Add(path);
                            Count(path, MetadataRules.Captured(manifest.Metadata), first.Applied);
                            Flag(manifest, path, destination, EntryKind.File, shares: first.Landing);
                            continue;
                        }
                        else
                        {
                            notes.Add(new RecoveryNote(
                                RecoveryNoteKind.NotLinked, path, Reason: Strings.RecoverySession_NoHardLink));
                        }
                    }

                    if (await RestoreFileAsync(manifest, path, destination, names, after).ConfigureAwait(false) is { } applied)
                    {
                        restored++;
                        landed.Add(path);
                        Flag(manifest, path, destination, EntryKind.File);
                        if (group is not null)
                        {
                            groups.TryAdd(group, (key!, destination, applied));
                        }
                    }
                    else
                    {
                        failed++;
                    }
                }

                next = tree.Continuation;
            }
        }

        // Whatever stands at a name a link takes, a link or a file, is
        // replaced as a file's rename replaces it; a folder there is not.
        static void Clear(string destination)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            if (new FileInfo(destination).LinkTarget is not null || File.Exists(destination))
            {
                File.Delete(destination);
            }
        }

        // A later name of a hard-link group shares its first name's file,
        // whose flags are set once.
        void Flag(FileVersionManifest manifest, string path, string destination, EntryKind kind, string? shares = null)
        {
            if (MetadataRules.FileFlagsOf(manifest.Metadata, manifest.CaptureDiagnostics) is var wanted && wanted != FileFlagBits.None)
            {
                flagged.Add((path, destination, wanted, kind, shares));
            }
        }

        // Once the tree has landed and before any folder settles. What stands
        // where an item landed is held to what landed there, as a folder is
        // before it settles, because the run has been long.
        void SetFlags()
        {
            var given = new Dictionary<string, FileFlagBits>(StringComparer.Ordinal);
            foreach (var (path, destination, wanted, kind, shares) in flagged)
            {
                FileFlagBits flags;
                if (shares is { } first)
                {
                    flags = given.GetValueOrDefault(first) & wanted;
                }
                else
                {
                    flags = IsStillWhatLanded(root, path, destination, kind) ? writer.WriteFlags(destination, wanted, kind) : FileFlagBits.None;
                    given[destination] = flags;
                }

                NoteFlags(path, wanted, flags);
            }
        }

        // Each item notes, in the receipt's words, the flags that did not land.
        void NoteFlags(string path, FileFlagBits wanted, FileFlagBits given)
        {
            if (MetadataRules.FileFlagsNotApplied(wanted, given) is { } words)
            {
                notes.Add(new RecoveryNote(RecoveryNoteKind.FlagsNotApplied, path, Reason: words));
            }
        }

        // The link's metadata goes onto the link, never through it. A
        // junction is made through the junction maker; one it refuses leaves
        // nothing. Windows resolves only its own separators in a link, and
        // makes a folder's link apart from a file's.
        bool MakeLink(
            FileVersionManifest manifest,
            string path,
            string destination,
            string target,
            HashSet<string> foldersHere,
            IMountPoints? junction,
            FolderAccountNames names)
        {
            if (junction is not null)
            {
                if (!Placed(path, () => Clear(destination)))
                {
                    return false;
                }

                if (junction.Make(destination, target) is { } refused)
                {
                    notes.Add(new RecoveryNote(RecoveryNoteKind.WriteFailed, path, Detail: refused));
                    return false;
                }
            }
            else
            {
                var made = OperatingSystem.IsWindows() ? SymbolicLinks.TargetOnWindows(target) : target;
                var asFolder = OperatingSystem.IsWindows() && SymbolicLinks.PointsAtAFolder(
                    manifest.Metadata.FileAttributes,
                    () => SymbolicLinks.PathNamed(destination, made) is var named
                        && (foldersHere.Contains(named) || Directory.Exists(named)));
                if (!Placed(path, () =>
                    {
                        Clear(destination);
                        SymbolicLinks.Create(destination, made, asFolder);
                    }))
                {
                    return false;
                }
            }

            Count(
                path,
                MetadataRules.Captured(manifest.Metadata),
                writer.Write(destination, manifest.Metadata, EntryKind.Symlink, names).Applied);
            return true;
        }

        // A file or a link at a FIFO's name is replaced, as at a link's. The
        // FIFO is given its metadata only by calls that name it, since an
        // open waits for its other end; flags are set only through a
        // descriptor, so are not given.
        bool MakeFifo(FileVersionManifest manifest, string path, string destination, FolderAccountNames names)
        {
            if (!Placed(path, () =>
                {
                    Clear(destination);
                    if (SpecialFiles.TryMakeFifo(destination) is { } refused)
                    {
                        throw new IOException(refused);
                    }
                }))
            {
                return false;
            }

            Count(
                path,
                MetadataRules.Captured(manifest.Metadata),
                writer.Write(destination, manifest.Metadata, EntryKind.Special, names).Applied);
            NoteFlags(path, MetadataRules.FileFlagsOf(manifest.Metadata, manifest.CaptureDiagnostics), FileFlagBits.None);
            return true;
        }

        // Each stream a landed file carries, written onto it in the form the
        // platform keeps streams in, by the executor's rule (ADR-0174
        // Amendment 1; ADR-0179 Amendment 1); whether every one landed. One
        // that did not is noted, and the file still restores.
        async ValueTask<bool> WriteStreamsAsync(FileVersionManifest manifest, string path, string destination)
        {
            if (manifest.Metadata.AlternateStreams.Count == 0
                || await AlternateStreams.WriteBackOnThisPlatformAsync(
                    destination, manifest.Metadata, ReadStreamAsync, streams, cancellationToken).ConfigureAwait(false) is not { } left)
            {
                return false;
            }

            foreach (var why in left)
            {
                notes.Add(new RecoveryNote(RecoveryNoteKind.StreamNotWritten, path, Reason: why));
            }

            return left.Count == 0;
        }

        // A stream's content, from a record the blob reader authenticates and
        // checks against its content identifier, or why it will not read.
        async ValueTask<(byte[]? Content, string? Unread)> ReadStreamAsync(ObjectId objectId, CancellationToken token)
        {
            if (!_records.TryGetValue(objectId, out var located))
            {
                return (null, Strings.RecoverySession_RecordInNoBlob);
            }

            var read = await located.Reader.ReadRecordAsync(located.Entry, token).ConfigureAwait(false);
            return read.Outcome == RecordReadOutcome.Ok ? (read.Plaintext, null) : (null, Strings.FormatRecoverySession_RecordRead(read.Outcome));
        }

        // A file's pieces in its order a stretch at a time: the manifest's
        // own, or each of its reference runs, read as any record is, so a
        // run that will not read is noted as its record (ADR-0202).
        async IAsyncEnumerable<IEnumerable<(ulong Offset, SegmentReference? Reference, SparseExtent? Extent)>> StretchesAsync(
            FileVersionManifest manifest, string path)
        {
            if (manifest.ReferenceRuns.Count == 0)
            {
                yield return PiecesOf(manifest.SegmentReferences, manifest.SparseExtents);
                yield break;
            }

            await foreach (var run in ReferenceRunReader.ReadAsync(
                manifest,
                async (runId, token) => await ReadRecordAsync(runId, path, notes, token).ConfigureAwait(false) is { } record
                    ? new ReadOnlyMemory<byte>(record)
                    : default(ReadOnlyMemory<byte>?),
                cancellationToken).ConfigureAwait(false))
            {
                yield return PiecesOf(run.SegmentReferences, run.SparseExtents);
            }
        }

        static IEnumerable<(ulong Offset, SegmentReference? Reference, SparseExtent? Extent)> PiecesOf(
            IReadOnlyList<SegmentReference> references, IReadOnlyList<SparseExtent> extents) =>
            references
                .Select(reference => (Offset: (ulong)reference.LogicalOffset,
                    Reference: (SegmentReference?)reference, Extent: (SparseExtent?)null))
                .Concat(extents.Select(extent =>
                    (extent.Offset, (SegmentReference?)null, (SparseExtent?)extent)))
                .OrderBy(piece => piece.Item1);

        // What the landed file got of its captured metadata, or null where
        // it did not land. after: what the walk reads once the file is done.
        async ValueTask<CapturedMetadata?> RestoreFileAsync(
            FileVersionManifest manifest, string path, string destination, FolderAccountNames names, WalkAhead after)
        {
            var spool = RestorePaths.SpoolBeside(destination, "recover");

            try
            {
                using var wholeFile = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

                // Whatever stands at the spool's name, a link included, is
                // removed rather than opened, and the spool is then made new,
                // which refuses a name that is there again (ADR-0152).
                FileStream? made = null;
                if (!Placed(path, () =>
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                        File.Delete(spool);
                        // A large file's holes are in its runs, read only as
                        // it is written (ADR-0202), so its spool may hold them
                        // from the start.
                        made = SparseFile.Create(
                            spool, FileMode.CreateNew, holes: manifest.SparseExtents.Count > 0 || manifest.ReferenceRuns.Count > 0);
                    }))
                {
                    return null;
                }

                var output = made!;
                await using (output.ConfigureAwait(false))
                {
                    try
                    {
                        // A large file is read a reference run at a time
                        // (ADR-0202), each through this tool's own reader.
                        await foreach (var pieces in StretchesAsync(manifest, path).ConfigureAwait(false))
                        {
                            var stretch = pieces.ToList();
                            for (var at = 0; at < stretch.Count; at++)
                            {
                                var (_, reference, extent) = stretch[at];
                                if (reference is { } segment)
                                {
                                    if (!_records.TryGetValue(segment.ObjectId, out var located))
                                    {
                                        notes.Add(new RecoveryNote(RecoveryNoteKind.SegmentMissing, path, Record: segment.ObjectId));
                                        return null;
                                    }

                                    // A file read a reference run at a time has
                                    // more of its own after this stretch, so
                                    // nothing after the file is read next.
                                    if (ContentHeldFor(located) is null)
                                    {
                                        await HoldContentRunAsync(
                                                located,
                                                stretch.Skip(at + 1).Where(piece => piece.Reference is not null).Select(piece => piece.Reference!.Value.ObjectId),
                                                manifest.ReferenceRuns.Count == 0 ? after : null,
                                                cancellationToken)
                                            .ConfigureAwait(false);
                                    }

                                    var read = await located.Reader.ReadRecordAsync(located.Entry, ContentHeldFor(located), cancellationToken)
                                        .ConfigureAwait(false);
                                    if (read.Outcome != RecordReadOutcome.Ok)
                                    {
                                        notes.Add(new RecoveryNote(
                                            RecoveryNoteKind.SegmentUnreadable, path, Outcome: read.Outcome, Detail: read.Detail));
                                        return null;
                                    }

                                    // In the call, as the engine writes its spool: the
                                    // handle is synchronous and the stream holds no buffer.
                                    output.Write(read.Plaintext!);
                                    wholeFile.AppendData(read.Plaintext!);
                                }
                                else if (extent is { } hole)
                                {
                                    // The hash covers the zeroes a hole reads as (06
                                    // §4.2); the spool skips it, so it stays a hole
                                    // wherever the output's filesystem can hold one
                                    // (09 §4).
                                    var zeroes = new byte[Math.Min(hole.Length, 64 * 1024)];
                                    var remaining = (long)hole.Length;
                                    while (remaining > 0)
                                    {
                                        var block = (int)Math.Min(remaining, zeroes.Length);
                                        wholeFile.AppendData(zeroes.AsSpan(0, block));
                                        remaining -= block;
                                    }

                                    output.Seek((long)hole.Length, SeekOrigin.Current);
                                }
                            }
                        }
                    }
                    catch (ReferenceRunMissingException)
                    {
                        // The read that missed it noted the run's record.
                        return null;
                    }
                    catch (ManifestValidationException damaged)
                    {
                        // A run that does not follow the one before it: the
                        // file cannot be read whole, and is never put down short.
                        notes.Add(new RecoveryNote(RecoveryNoteKind.RecordUnreadable, path, Detail: damaged.Message));
                        return null;
                    }

                    // A file ending in a hole has nothing written past its
                    // last data, so its length is set rather than reached: to
                    // where the last piece ends, which is where the hash
                    // stopped.
                    output.SetLength(output.Position);
                }

                Span<byte> hash = stackalloc byte[32];
                wholeFile.GetHashAndReset(hash);
                if (!hash.SequenceEqual(manifest.WholeFileHash.Span))
                {
                    notes.Add(new RecoveryNote(RecoveryNoteKind.HashMismatch, path));
                    return null;
                }

                if (!Placed(path, () => RestorePaths.MoveOver(spool, destination)))
                {
                    return null;
                }

                // Streams before the times, which writing one moves (ADR-0174).
                var streamsWritten = await WriteStreamsAsync(manifest, path, destination).ConfigureAwait(false);
                var applied = writer.Write(destination, manifest.Metadata, EntryKind.File, names).Applied
                    | (streamsWritten ? CapturedMetadata.AlternateStreams : CapturedMetadata.None);
                Count(path, MetadataRules.Captured(manifest.Metadata), applied);
                return applied;
            }
            finally
            {
                Unspool(spool, path);
            }
        }

        // An append-only folder lets the spool be made in it and neither
        // renamed nor removed, so the file fails alone and its note names
        // what stays, for whoever clears the flag (ADR-0180 Amendment 7).
        void Unspool(string spool, string path)
        {
            try
            {
                if (File.Exists(spool))
                {
                    File.Delete(spool);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                var stays = Strings.FormatRecoverySession_SpoolStays(Path.GetFileName(spool), exception.Message);
                var at = notes.FindLastIndex(note => note.Path == path);
                if (at >= 0 && notes[at].Kind == RecoveryNoteKind.WriteFailed)
                {
                    notes[at] = notes[at] with { Detail = $"{notes[at].Detail}; {stays}" };
                }
                else
                {
                    notes.Add(new RecoveryNote(RecoveryNoteKind.WriteFailed, path, Detail: stays));
                }
            }
        }
    }

    /// <summary>
    /// The hard-link group a file's name is one of, and what it must agree
    /// on with that group's first name to be the same file again, by the
    /// rule the executor holds to (ADR-0156); nulls for a file of no group.
    /// </summary>
    private static (string? Group, string? Key) GroupOf(FileVersionManifest manifest) =>
        (HardLinkGroups.GroupOf(manifest), HardLinkGroups.KeyOf(manifest));

    /// <summary>
    /// Where a tree entry named <paramref name="name"/> at
    /// <paramref name="path"/> is written under <paramref name="root"/>, by
    /// the executor's rule (ADR-0152), or why it is not.
    /// </summary>
    /// <remarks>
    /// A name that is not a plain component — '..', a separator, a rooted
    /// form — or a path that leaves the output through a link already there
    /// would write outside it. The name is held to the rule alone first,
    /// since one holding a separator reads as two once joined.
    /// </remarks>
    private static bool TryPlace(string root, string path, string name, out string destination, out string why)
    {
        if (!RestorePaths.IsPlainComponent(name, out why))
        {
            destination = string.Empty;
            return false;
        }

        return RestorePaths.TryResolve(root, path, out destination, out why);
    }

    /// <summary>
    /// A folder the tool made or found, and what it is given once nothing
    /// more will land in it.
    /// </summary>
    /// <param name="Path">Its path inside the snapshot, slash-separated.</param>
    /// <param name="Destination">Where it was made.</param>
    /// <param name="Found">Whether a folder already stood there.</param>
    /// <param name="Captured">What was captured with it.</param>
    /// <param name="Values">The captured values the writer can apply.</param>
    /// <param name="Names">What the head of its chain names the accounts its own access lists name by number.</param>
    private sealed record Folder(
        string Path, string Destination, bool Found, CapturedMetadata Captured, EntryMetadata Values, FolderAccountNames Names);

    /// <summary>How many folders deep <paramref name="path"/> lies.</summary>
    private static int Depth(string path) => path.Count(character => character == '/');

    /// <summary>
    /// Whether what stands at <paramref name="destination"/> is still what
    /// the tool landed there for <paramref name="path"/>: reached through
    /// folders it made, none a link, and a file of its own or a link, as
    /// <paramref name="kind"/> says it was.
    /// </summary>
    private static bool IsStillWhatLanded(string outputDirectory, string path, string destination, EntryKind kind) =>
        (path.LastIndexOf('/') is var slash && (slash < 0 || IsStillTheFolderMade(outputDirectory, path[..slash])))
        && new FileInfo(destination) is var info
        && (kind == EntryKind.Symlink ? info.LinkTarget is not null : info is { Exists: true, LinkTarget: null });

    /// <summary>
    /// Whether every folder from <paramref name="outputDirectory"/> down to
    /// <paramref name="path"/> is still a folder and none is a link.
    /// </summary>
    /// <remarks>
    /// A folder's metadata goes on at the end of the run, so whoever can
    /// write beside it has had the rest of the run to put a link in its
    /// place or in an ancestor's. Written through a link, the folder's
    /// permissions and times would land on whatever the link points at.
    /// </remarks>
    private static bool IsStillTheFolderMade(string outputDirectory, string path)
    {
        var built = outputDirectory;
        foreach (var component in path.Split('/'))
        {
            built = Path.Combine(built, component);
            if (new DirectoryInfo(built) is not { Exists: true, LinkTarget: null })
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Reads <paramref name="objectId"/> from the run the walk holds when that
    /// covers it, and alone otherwise, keeping the run.
    /// </summary>
    /// <param name="objectId">The record to read.</param>
    /// <param name="path">The entry it serves, or null for the root tree.</param>
    /// <param name="notes">Where a failure is noted.</param>
    /// <param name="cancellationToken">Abandons the read.</param>
    private ValueTask<byte[]?> ReadRecordAsync(
        ObjectId objectId, string? path, List<RecoveryNote> notes, CancellationToken cancellationToken) =>
        ReadRecordAsync(objectId, after: null, path, notes, cancellationToken);

    /// <summary>
    /// Reads <paramref name="objectId"/> from the run the walk holds when that
    /// covers it. Where it does not and <paramref name="after"/> names what the
    /// walk reads next, it first holds a run of the record's blob that covers
    /// it and those of <paramref name="after"/> that lie in that blob within
    /// <see cref="ManifestRunBytes"/> (ADR-0254).
    /// </summary>
    /// <param name="objectId">The record to read.</param>
    /// <param name="after">What the walk reads next, in that order; null to hold no new run.</param>
    /// <param name="path">The entry it serves, or null for the root tree.</param>
    /// <param name="notes">Where a failure is noted.</param>
    /// <param name="cancellationToken">Abandons the read.</param>
    private async ValueTask<byte[]?> ReadRecordAsync(
        ObjectId objectId, WalkAhead? after, string? path, List<RecoveryNote> notes, CancellationToken cancellationToken)
    {
        if (!_records.TryGetValue(objectId, out var located))
        {
            notes.Add(new RecoveryNote(RecoveryNoteKind.RecordMissing, path, Record: objectId));
            return null;
        }

        if (after is not null && HeldFor(located) is null)
        {
            await HoldRunAsync(located, after, cancellationToken).ConfigureAwait(false);
        }

        var read = await located.Reader.ReadRecordAsync(located.Entry, HeldFor(located), cancellationToken).ConfigureAwait(false);
        if (read.Outcome != RecordReadOutcome.Ok)
        {
            notes.Add(new RecoveryNote(RecoveryNoteKind.RecordUnreadable, path, Outcome: read.Outcome, Detail: read.Detail));
            return null;
        }

        return read.Plaintext;
    }

    /// <summary>The run the walk holds, when it is of the record's own blob and covers the whole record.</summary>
    private BlobRun? HeldFor((BlobReader Reader, RecordTableEntry Entry) located) => Covering(_held, located);

    /// <summary>The run of content the walk holds, when it is of the segment's own blob and covers the whole segment.</summary>
    private BlobRun? ContentHeldFor((BlobReader Reader, RecordTableEntry Entry) located) => Covering(_heldContent, located);

    private static BlobRun? Covering((BlobReader Reader, BlobRun Run)? held, (BlobReader Reader, RecordTableEntry Entry) located) =>
        held is { } run
        && ReferenceEquals(run.Reader, located.Reader)
        && run.Run.TrySlice((long)located.Entry.PhysicalOffset, located.Reader.RecordLength(located.Entry), out _)
            ? run.Run
            : null;

    /// <summary>
    /// Holds a run of the blob <paramref name="located"/> lies in that covers
    /// it and each of <paramref name="after"/>, taken in order, that lies in
    /// the same blob and keeps the run within <see cref="ManifestRunBytes"/>;
    /// holds none where none does, so the record is read alone.
    /// </summary>
    /// <remarks>
    /// A run may reach back before the record as well as past it: a folder's
    /// files are not always laid out in the order the walk reads them.
    /// </remarks>
    private async ValueTask HoldRunAsync(
        (BlobReader Reader, RecordTableEntry Entry) located, WalkAhead after, CancellationToken cancellationToken)
    {
        var start = (long)located.Entry.PhysicalOffset;
        var end = start + located.Reader.RecordLength(located.Entry);
        var joined = false;
        foreach (var record in after.Records().Take(ManifestRunLookahead))
        {
            if (_records.TryGetValue(record, out var next) && ReferenceEquals(next.Reader, located.Reader))
            {
                var from = (long)next.Entry.PhysicalOffset;
                var through = from + next.Reader.RecordLength(next.Entry);
                if (Math.Max(end, through) - Math.Min(start, from) <= ManifestRunBytes)
                {
                    (start, end, joined) = (Math.Min(start, from), Math.Max(end, through), true);
                }
            }
        }

        _held = null;
        if (joined)
        {
            _held = await ReadRunAsync(located.Reader, start, end, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Holds a run of the blob the segment <paramref name="located"/> lies in
    /// that covers it and the segments the walk reads after it, in the order
    /// it reads them: <paramref name="rest"/>, then those of the files the
    /// walk reaches after <paramref name="after"/>. It takes them while each
    /// lies in the same blob, no further from the run than
    /// <see cref="ContentRunBridgeBytes"/>, and keeps the run within
    /// <see cref="ContentRunBytes"/>, and stops at the first that does not
    /// (ADR-0255). Holds none where none joins, so the segment is read alone.
    /// </summary>
    /// <param name="located">The segment the walk reads now.</param>
    /// <param name="rest">The segments of its stretch after it.</param>
    /// <param name="after">What the walk reads once the file is done; null where it reads more of the file first.</param>
    /// <param name="cancellationToken">Abandons the read.</param>
    private async ValueTask HoldContentRunAsync(
        (BlobReader Reader, RecordTableEntry Entry) located,
        IEnumerable<ObjectId> rest,
        WalkAhead? after,
        CancellationToken cancellationToken)
    {
        var start = (long)located.Entry.PhysicalOffset;
        var end = start + located.Reader.RecordLength(located.Entry);
        var joined = false;

        bool Join(ObjectId segment)
        {
            if (!_records.TryGetValue(segment, out var next) || !ReferenceEquals(next.Reader, located.Reader))
            {
                return false;
            }

            var from = (long)next.Entry.PhysicalOffset;
            var through = from + next.Reader.RecordLength(next.Entry);
            if (Math.Max(from - end, start - through) > ContentRunBridgeBytes
                || Math.Max(end, through) - Math.Min(start, from) > ContentRunBytes)
            {
                return false;
            }

            (start, end, joined) = (Math.Min(start, from), Math.Max(end, through), true);
            return true;
        }

        if (rest.All(Join) && after is not null)
        {
            for (var ahead = after; ahead is not null; ahead = ahead.Then)
            {
                if (!await OfferFolderAsync(ahead.Page, ahead.From, Join, cancellationToken).ConfigureAwait(false))
                {
                    break;
                }
            }
        }

        _heldContent = null;
        if (joined)
        {
            _heldContent = await ReadRunAsync(located.Reader, start, end, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Offers <paramref name="join"/> the segments of each file the walk
    /// reaches from entry <paramref name="from"/> of <paramref name="page"/>
    /// to the end of its folder, in the order it reads them, descending into
    /// folders and through the pages after. Learns them only from the run the
    /// walk holds; false at the first record that run does not hold or that
    /// will not read, at a file read a reference run at a time, and at the
    /// first segment <paramref name="join"/> refuses.
    /// </summary>
    /// <remarks>
    /// Every segment the walk reads next is offered, and more: a file the walk
    /// will refuse, or a later name of a hard-link group, is offered as any
    /// file. A run that covers such a file reads it and drops it. A file the
    /// plan cannot learn about ends it, so no segment the walk reads lies
    /// between two the run was planned for.
    /// </remarks>
    private async ValueTask<bool> OfferFolderAsync(
        TreeManifest page, int from, Func<ObjectId, bool> join, CancellationToken cancellationToken)
    {
        for (var current = page; ; from = 0)
        {
            for (var at = from; at < current.Entries.Count; at++)
            {
                var entry = current.Entries[at];
                if (entry.EntryKind == EntryKind.DirectoryPlaceholder)
                {
                    if (await HeldTreeAsync(entry.ObjectId, cancellationToken).ConfigureAwait(false) is not { } folder
                        || !await OfferFolderAsync(folder, 0, join, cancellationToken).ConfigureAwait(false))
                    {
                        return false;
                    }

                    continue;
                }

                if (await HeldRecordAsync(entry.ObjectId, cancellationToken).ConfigureAwait(false) is not { } bytes
                    || !TryDecodeManifest(bytes, out var manifest)
                    || manifest.ReferenceRuns.Count > 0)
                {
                    return false;
                }

                if (manifest.EntryKind == EntryKind.File
                    && !manifest.SegmentReferences.OrderBy(reference => reference.LogicalOffset).All(reference => join(reference.ObjectId)))
                {
                    return false;
                }
            }

            if (current.Continuation is not { } continuation)
            {
                return true;
            }

            if (await HeldTreeAsync(continuation, cancellationToken).ConfigureAwait(false) is not { } next)
            {
                return false;
            }

            current = next;
        }
    }

    /// <summary>The page <paramref name="objectId"/> names, from the run the walk holds; null where it does not hold it whole.</summary>
    private async ValueTask<TreeManifest?> HeldTreeAsync(ObjectId objectId, CancellationToken cancellationToken)
    {
        if (await HeldRecordAsync(objectId, cancellationToken).ConfigureAwait(false) is not { } bytes)
        {
            return null;
        }

        try
        {
            return TreeManifestCodec.Decode(bytes);
        }
        catch (ManifestValidationException)
        {
            return null;
        }
    }

    private static bool TryDecodeManifest(byte[] bytes, out FileVersionManifest manifest)
    {
        try
        {
            manifest = FileVersionManifestCodec.Decode(bytes);
            return true;
        }
        catch (ManifestValidationException)
        {
            manifest = null!;
            return false;
        }
    }

    /// <summary>
    /// <paramref name="objectId"/>'s record from the run the walk holds, read
    /// as any record is; null where that run does not cover it or it will not
    /// read, noting nothing: the walk notes it when it reads it.
    /// </summary>
    private async ValueTask<byte[]?> HeldRecordAsync(ObjectId objectId, CancellationToken cancellationToken)
    {
        if (!_records.TryGetValue(objectId, out var located) || HeldFor(located) is not { } run)
        {
            return null;
        }

        var read = await located.Reader.ReadRecordAsync(located.Entry, run, cancellationToken).ConfigureAwait(false);
        return read.Outcome == RecordReadOutcome.Ok ? read.Plaintext : null;
    }

    /// <summary>
    /// Bytes <paramref name="start"/> to <paramref name="end"/> of
    /// <paramref name="reader"/>'s blob, or null where the store will not
    /// serve them: each record they would have covered is then read alone,
    /// which says what is wrong with it, if anything is.
    /// </summary>
    private async ValueTask<(BlobReader Reader, BlobRun Run)?> ReadRunAsync(
        BlobReader reader, long start, long end, CancellationToken cancellationToken)
    {
        try
        {
            return (reader, new BlobRun(
                start,
                await BlobReader.ReadRangeAsync(_store, reader.StoreKey, start, end - start, cancellationToken).ConfigureAwait(false)));
        }
        catch (Exception exception) when (exception is BlobFormatException or IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// What the walk reads after a record, in the order it reads it: the rest
    /// of the page the record is on and the page after that, then what the
    /// walk reads once that page's folder is done.
    /// </summary>
    /// <param name="Page">The page the record is on.</param>
    /// <param name="From">The first of <paramref name="Page"/>'s entries still to read.</param>
    /// <param name="Then">What follows the page's folder; null at the snapshot's root.</param>
    private sealed record WalkAhead(TreeManifest Page, int From, WalkAhead? Then)
    {
        public IEnumerable<ObjectId> Records()
        {
            for (var ahead = this; ahead is not null; ahead = ahead.Then)
            {
                for (var index = ahead.From; index < ahead.Page.Entries.Count; index++)
                {
                    yield return ahead.Page.Entries[index].ObjectId;
                }

                if (ahead.Page.Continuation is { } continuation)
                {
                    yield return continuation;
                }
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var reader in _readers)
        {
            reader.Dispose();
        }

        _objectIdDeriver.Dispose();
        _credential.Dispose();
        _sealedContentKeyOpener?.Dispose();
        _authority?.Dispose();
    }

    // The reader asks for a blob's STRUCTURE class, which is the metadata
    // plane for every blob — a sealed data blob's footer derives from the
    // metadata key too (ADR-0042 §2). There is no data key to hand out.
    private byte[] DeriveClassKey(BlobClass blobClass, KeyGeneration generation) =>
        blobClass == BlobClass.Metadata
            ? _credential.DeriveMetadataKey(generation)
            : throw new InvalidOperationException(Resources.Strings.RecoverySession_RepositoryHoldsNoData);
}
