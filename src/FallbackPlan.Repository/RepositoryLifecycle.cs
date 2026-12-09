using Bodu;
using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Descriptor;
using FallbackPlan.Repository.Format.Lifecycle;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Repository.Resources;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FallbackPlan.Repository;

/// <summary>
/// An opened repository: the verified descriptor, the derived key set, and
/// the current generations — everything discovery steps 1–2 of
/// specification 01 §6 produce.
/// </summary>
public sealed class OpenedRepository : IDisposable
{
    internal OpenedRepository(
        RepositoryDescriptor descriptor,
        RepositoryKeySet keys,
        RepositoryWriteCredential credential,
        KeyGeneration currentDataGeneration,
        KeyGeneration currentMetadataGeneration,
        bool kdfBelowCreationMinimums,
        ushort effectiveFormatVersion)
    {
        Descriptor = descriptor;
        Keys = keys;
        Credential = credential;
        CurrentDataGeneration = currentDataGeneration;
        CurrentMetadataGeneration = currentMetadataGeneration;
        KdfBelowCreationMinimums = kdfBelowCreationMinimums;
        EffectiveFormatVersion = effectiveFormatVersion;
    }

    /// <summary>The verified descriptor.</summary>
    public RepositoryDescriptor Descriptor { get; }

    /// <summary>
    /// The format version this repository <em>writes</em> — the descriptor's
    /// own, or higher when a signed upgrade record says so (specification
    /// 11 §5.1). Everything that seals or publishes reads this; the
    /// descriptor's <c>FormatVersion</c> keeps meaning what the repository
    /// was <em>created</em> at and never moves.
    /// </summary>
    /// <remarks>
    /// It is fixed at open, so an upgrade written to a repository something
    /// already holds open takes effect when that handle is next opened. A
    /// caller that writes an upgrade against a cached handle is responsible
    /// for dropping it — which is why the service's upgrade path evicts.
    /// </remarks>
    public ushort EffectiveFormatVersion { get; }

    /// <summary>
    /// Whether this build implements the effective format, and so may write
    /// the repository (specification 11 §5.3). One a newer build upgraded
    /// past it is opened, read, restored, verified and copied as any other,
    /// and nothing is written into it: no object authored, and none reclaimed
    /// on this build's reading of what is live.
    /// </summary>
    public bool WritableByThisBuild => FormatVersions.IsWritable(EffectiveFormatVersion);

    /// <summary>The repository identity, from the descriptor.</summary>
    public RepositoryId RepositoryId => Descriptor.RepositoryId;

    /// <summary>The derived key set.</summary>
    public RepositoryKeySet Keys { get; }

    /// <summary>The write credential — what signers and per-generation keys derive from.</summary>
    public RepositoryWriteCredential Credential { get; }

    /// <summary>The current data-plane generation (specification 03 §9).</summary>
    public KeyGeneration CurrentDataGeneration { get; }

    /// <summary>The current metadata-key generation (specification 03 §9).</summary>
    public KeyGeneration CurrentMetadataGeneration { get; }

    /// <summary>
    /// Whether the descriptor requires the unstable-format warning
    /// (specification 01 §3.2): pre-1.0 repositories carry no
    /// forward-compatibility guarantee, and a user pointing their only copy
    /// of something at one deserves to know.
    /// </summary>
    public bool UnstableFormatWarning => Descriptor.UnstableFormat;

    /// <summary>
    /// Whether the stored KDF parameters fall below today's creation
    /// minimums — accepted (stored parameters are facts) but worth a warning
    /// (specification 03 §2).
    /// </summary>
    public bool KdfBelowCreationMinimums { get; }

    /// <inheritdoc />
    public void Dispose()
    {
        Keys.Dispose();
        Credential.Dispose();
    }
}

/// <summary>
/// Creates and opens repositories (specification 01 §3, §6; FR-REP-002,
/// FR-ARCH-008). A repository is one object before it is anything else: the
/// descriptor at <c>/repository-format</c>, which carries the public salt,
/// the Argon2id parameters and the sealing public key (ADR-0042 §1). Every
/// open starts there — the write credential proves itself against the
/// descriptor's public key, and a passphrase re-derives the whole authority
/// from the descriptor's salt and proves it the same way. Nothing is
/// unwrapped; equality is the verifier.
/// </summary>
public static class RepositoryLifecycle
{
    /// <summary>The descriptor's fixed store key (specification 01 §2).</summary>
    public static readonly ObjectKey DescriptorKey = ObjectKey.Parse("repository-format");

    /// <summary>
    /// Reads and verifies the descriptor alone — discovery step 1, for
    /// callers that need to know what they are looking at (which format,
    /// which public key, which KDF parameters) before deciding how to open.
    /// </summary>
    /// <exception cref="RepositoryOpenException">The store holds no verifiable descriptor.</exception>
    public static async ValueTask<RepositoryDescriptor> ReadDescriptorAsync(
        IObjectStore store, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(store);

        var descriptorBytes = await ReadWholeObjectAsync(store, DescriptorKey, cancellationToken).ConfigureAwait(false)
            ?? throw new RepositoryOpenException(Strings.RepositoryLifecycle_NoRepositoryFormatObjectExists);

        return ParseDescriptorOrThrow(descriptorBytes);
    }

    /// <summary>
    /// Creates a repository from a passphrase (ADR-0042 §1): random identity
    /// and salt, the whole key material derived from the passphrase, the
    /// sealing public key recorded in the descriptor — and nothing else
    /// stored, because nothing is wrapped. The returned pair carries the
    /// write bundle for the service and, this once, the read authority —
    /// creation holds the passphrase anyway; the caller zeroes both by
    /// disposing.
    /// </summary>
    /// <exception cref="ArgumentException">The settings are invalid, or KDF parameters fall below the creation minimums.</exception>
    /// <exception cref="IOException">The store refused the descriptor — the location already holds a repository.</exception>
    public static async ValueTask<(OpenedRepository Repository, RepositoryReadAuthority Authority)> CreateFromPassphraseAsync(
        IObjectStore store,
        Passphrase passphrase,
        RepositoryCreationSettings settings,
        ulong createdAtUnixMilliseconds,
        CancellationToken cancellationToken,
        ILogger? logger = null)
    {
        var created = await CreateFromPassphraseCoreAsync(
            store, passphrase, settings, createdAtUnixMilliseconds, cancellationToken).ConfigureAwait(false);
        Log.RepositoryCreated(
            logger ?? NullLogger.Instance, created.Repository.RepositoryId,
            created.Repository.Descriptor.FormatVersion);
        return created;
    }

    // The public entry point above is the whole of this method's diagnostics:
    // one place that reports what was created or refused, rather than a log
    // call beside every throw.
    private static async ValueTask<(OpenedRepository Repository, RepositoryReadAuthority Authority)> CreateFromPassphraseCoreAsync(
        IObjectStore store,
        Passphrase passphrase,
        RepositoryCreationSettings settings,
        ulong createdAtUnixMilliseconds,
        CancellationToken cancellationToken)
    {
        Refuse(StoreAdmission.RefuseForWriting(store.Capabilities));

        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(passphrase);
        ThrowHelper.ThrowIfNull(settings);

        var validation = settings.Validate();
        if (!validation.IsValid)
        {
            throw new ArgumentException(
                "The creation settings are invalid: " + string.Join(", ", validation.Defects.Select(defect => defect.Name)),
                nameof(settings));
        }

        Span<byte> repositoryIdBytes = stackalloc byte[RepositoryId.Size];
        RandomNumberGenerator.Fill(repositoryIdBytes);
        var repositoryId = RepositoryId.FromBytes(repositoryIdBytes);

        var kdfSalt = new byte[KekDerivation.SaltLength];
        RandomNumberGenerator.Fill(kdfSalt);

        var authority = WriteOnlyDerivation.Derive(
            passphrase, settings.KdfParameters, kdfSalt, KdfValidationMode.CreateRepository);
        try
        {
            var descriptor = new RepositoryDescriptor(
                repositoryId,
                settings.FormatVersion,
                RequiredFeatures: RequiredFeaturesFor(settings.FormatVersion),
                OptionalFeatures: [],
                settings.KdfParameters,
                kdfSalt,
                createdAtUnixMilliseconds,
                settings.CreatedBy,
                UnstableFormat: true,
                authority.Credential.SealingPublicKey.ToArray());

            await PutWholeObjectAsync(store, DescriptorKey, RepositoryDescriptorCodec.Serialize(descriptor), cancellationToken)
                .ConfigureAwait(false);

            var opened = new OpenedRepository(
                descriptor,
                RepositoryKeySet.FromWriteCredential(authority.Credential),
                authority.Credential.Clone(),
                KeyGeneration.Zero,
                KeyGeneration.Zero,
                kdfBelowCreationMinimums: false,
                // A repository being created carries no upgrade record.
                effectiveFormatVersion: descriptor.FormatVersion);

            return (opened, authority);
        }
        catch
        {
            authority.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Creates a write-only repository from an already-derived write bundle —
    /// the service's half of the provisioning ceremony (ADR-0042 §4): the
    /// admin client ran Argon2id where the person typed, and what arrived
    /// here is the credential plus the KDF salt and parameters the descriptor
    /// must record so a later restore can re-derive. The service never held
    /// the passphrase, which is exactly why this overload exists. The trailing
    /// format version is <see cref="FormatLimits.FormatVersion"/> unless the
    /// caller asks for a newer one this build writes (specification 00 §5).
    /// </summary>
    /// <exception cref="ArgumentException">The salt is not exactly <see cref="KekDerivation.SaltLength"/> bytes.</exception>
    /// <exception cref="IOException">The store refused the descriptor — the location already holds a repository.</exception>
    public static async ValueTask<OpenedRepository> CreateAsync(
        IObjectStore store,
        RepositoryWriteCredential credential,
        ReadOnlyMemory<byte> kdfSalt,
        Argon2Parameters kdfParameters,
        string createdBy,
        ulong createdAtUnixMilliseconds,
        CancellationToken cancellationToken,
        ILogger? logger = null,
        ushort formatVersion = FormatLimits.FormatVersion)
    {
        var created = await CreateCoreAsync(
            store, credential, kdfSalt, kdfParameters, createdBy, createdAtUnixMilliseconds, formatVersion,
            cancellationToken)
            .ConfigureAwait(false);
        Log.RepositoryCreated(
            logger ?? NullLogger.Instance, created.RepositoryId, created.Descriptor.FormatVersion);
        return created;
    }

    // The public entry point above is the whole of this method's diagnostics:
    // one place that reports what opened or was refused, rather than a log call
    // beside every throw. Every refusal here is a RepositoryOpenException or a
    // KeyUnwrapFailedException by design, which is what makes that possible.
    /// <summary>
    /// What a new descriptor of this version must declare (01 §3.2): the
    /// sealed data plane and the reclaim authority always; relocatable
    /// records from format 3; index generations from format 4; delta
    /// checkpoints from format 5; file flags and link forms from format 6;
    /// stand-in failures from format 7; reference runs from format 8;
    /// unstated record lengths from format 9.
    /// </summary>
    private static ushort[] RequiredFeaturesFor(ushort formatVersion)
    {
        List<ushort> features =
        [
            RepositoryDescriptorCodec.FeatureSealedDataPlane,
            RepositoryDescriptorCodec.FeatureReclaimAuthority,
        ];
        if (FormatVersions.HasRelocatableRecords(formatVersion))
        {
            features.Add(RepositoryDescriptorCodec.FeatureRelocatableRecords);
        }

        if (FormatVersions.HasIndexGenerations(formatVersion))
        {
            features.Add(RepositoryDescriptorCodec.FeatureIndexGenerations);
        }

        if (FormatVersions.HasDeltaCheckpoints(formatVersion))
        {
            features.Add(RepositoryDescriptorCodec.FeatureDeltaCheckpoints);
        }

        if (FormatVersions.HasFileFlagsAndLinkForms(formatVersion))
        {
            features.Add(RepositoryDescriptorCodec.FeatureFileFlagsAndLinkForms);
        }

        if (FormatVersions.HasStandInFailures(formatVersion))
        {
            features.Add(RepositoryDescriptorCodec.FeatureStandInFailures);
        }

        if (FormatVersions.HasReferenceRuns(formatVersion))
        {
            features.Add(RepositoryDescriptorCodec.FeatureReferenceRuns);
        }

        if (FormatVersions.HasUnstatedRecordLengths(formatVersion))
        {
            features.Add(RepositoryDescriptorCodec.FeatureUnstatedRecordLengths);
        }

        if (FormatVersions.HasPaddedRecords(formatVersion))
        {
            features.Add(RepositoryDescriptorCodec.FeaturePaddedRecords);
        }

        if (FormatVersions.HasAccountNames(formatVersion))
        {
            features.Add(RepositoryDescriptorCodec.FeatureAccountNames);
        }

        if (FormatVersions.HasBlobSealingAgreements(formatVersion))
        {
            features.Add(RepositoryDescriptorCodec.FeatureBlobSealingAgreements);
        }

        return [.. features];
    }

    private static async ValueTask<OpenedRepository> CreateCoreAsync(
        IObjectStore store,
        RepositoryWriteCredential credential,
        ReadOnlyMemory<byte> kdfSalt,
        Argon2Parameters kdfParameters,
        string createdBy,
        ulong createdAtUnixMilliseconds,
        ushort formatVersion,
        CancellationToken cancellationToken)
    {
        Refuse(StoreAdmission.RefuseForWriting(store.Capabilities));

        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(credential);
        ThrowHelper.ThrowIfNull(kdfParameters);
        ThrowHelper.ThrowIfNullOrWhiteSpace(createdBy);

        if (!FormatVersions.IsReadable(formatVersion))
        {
            throw new ArgumentException(
                $"Format {formatVersion} cannot be created; formats {FormatVersions.SealedDataPlane} to "
                + $"{FormatLimits.LatestFormatVersion} can (specification 00 §5).",
                nameof(formatVersion));
        }

        if (kdfSalt.Length != KekDerivation.SaltLength)
        {
            throw new ArgumentException(
                $"The KDF salt must be exactly {KekDerivation.SaltLength} bytes.", nameof(kdfSalt));
        }

        Span<byte> repositoryIdBytes = stackalloc byte[RepositoryId.Size];
        RandomNumberGenerator.Fill(repositoryIdBytes);
        var repositoryId = RepositoryId.FromBytes(repositoryIdBytes);

        var descriptor = new RepositoryDescriptor(
            repositoryId,
            formatVersion,
            RequiredFeatures: RequiredFeaturesFor(formatVersion),
            OptionalFeatures: [],
            kdfParameters,
            kdfSalt.ToArray(),
            createdAtUnixMilliseconds,
            createdBy,
            UnstableFormat: true,
            credential.SealingPublicKey.ToArray());

        await PutWholeObjectAsync(store, DescriptorKey, RepositoryDescriptorCodec.Serialize(descriptor), cancellationToken)
            .ConfigureAwait(false);

        return new OpenedRepository(
            descriptor,
            RepositoryKeySet.FromWriteCredential(credential),
            credential.Clone(),
            KeyGeneration.Zero,
            KeyGeneration.Zero,
            kdfBelowCreationMinimums: !kdfParameters.ValidateCreationMinimums().IsValid,
            effectiveFormatVersion: descriptor.FormatVersion);
    }

    /// <summary>
    /// Opens a write-only repository with its write bundle — the service's
    /// everyday open (ADR-0042 §5): no passphrase, no content capability.
    /// The credential is verified against the descriptor's sealing public
    /// key, so a bundle belonging to another repository — or derived from a
    /// wrong passphrase — is refused by name before anything is read.
    /// </summary>
    /// <exception cref="RepositoryOpenException">The store holds no verifiable write-only repository, or the credential does not belong to it.</exception>
    public static async ValueTask<OpenedRepository> OpenAsync(
        IObjectStore store,
        RepositoryWriteCredential credential,
        CancellationToken cancellationToken,
        ILogger? logger = null,
        StoreUse use = StoreUse.Writing)
    {
        var log = logger ?? NullLogger.Instance;
        try
        {
            var opened = await OpenCoreAsync(store, credential, use, cancellationToken).ConfigureAwait(false);
            Log.RepositoryOpened(log, opened.RepositoryId, opened.Descriptor.FormatVersion);
            return opened;
        }
        catch (RepositoryOpenException refusal)
        {
            Log.RepositoryOpenRefused(log, refusal.Message);
            throw;
        }
    }

    // The public entry point above is the whole of this method's diagnostics:
    // one place that reports what opened or was refused, rather than a log call
    // beside every throw. Every refusal here is a RepositoryOpenException or a
    // KeyUnwrapFailedException by design, which is what makes that possible.
    private static async ValueTask<OpenedRepository> OpenCoreAsync(
        IObjectStore store,
        RepositoryWriteCredential credential,
        StoreUse use,
        CancellationToken cancellationToken)
    {
        Refuse(use == StoreUse.ReadingOnly
            ? StoreAdmission.RefuseForReading(store.Capabilities)
            : StoreAdmission.RefuseForWriting(store.Capabilities));

        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(credential);

        var descriptor = await ReadDescriptorAsync(store, cancellationToken).ConfigureAwait(false);

        if (!credential.SealingPublicKey.SequenceEqual(descriptor.SealingPublicKey.Span))
        {
            throw new RepositoryOpenException(Strings.RepositoryLifecycle_CredentialNotThisRepository);
        }

        return new OpenedRepository(
            descriptor,
            RepositoryKeySet.FromWriteCredential(credential),
            credential.Clone(),
            KeyGeneration.Zero,
            KeyGeneration.Zero,
            kdfBelowCreationMinimums: !descriptor.KdfParameters.ValidateCreationMinimums().IsValid,
            await ReadEffectiveFormatAsync(store, descriptor, credential, cancellationToken)
                .ConfigureAwait(false));
    }

    /// <summary>
    /// Opens a write-only repository for reading — the restore path
    /// (ADR-0042 §4): derives the whole authority from the passphrase and
    /// the descriptor's public salt and parameters, and proves it by
    /// comparing the derived public key against the descriptor's copy. No
    /// decryption is involved in the proof; equality is the verifier.
    /// </summary>
    /// <exception cref="RepositoryOpenException">The store holds no verifiable write-only repository.</exception>
    /// <exception cref="KeyUnwrapFailedException">The passphrase does not reproduce this repository's keys.</exception>
    public static async ValueTask<(OpenedRepository Repository, RepositoryReadAuthority Authority)> OpenForReadAsync(
        IObjectStore store,
        Passphrase passphrase,
        CancellationToken cancellationToken,
        ILogger? logger = null)
    {
        var log = logger ?? NullLogger.Instance;
        try
        {
            var opened = await OpenForReadCoreAsync(store, passphrase, cancellationToken)
                .ConfigureAwait(false);
            Log.RepositoryOpened(
                log, opened.Repository.RepositoryId, opened.Repository.Descriptor.FormatVersion);
            return opened;
        }
        catch (Exception refusal) when (refusal is RepositoryOpenException or KeyUnwrapFailedException)
        {
            // The wrong passphrase reaches here as a KeyUnwrapFailedException,
            // and from an operator's side it is the same event as any other
            // refusal to open: they pointed at an archive and did not get in.
            Log.RepositoryOpenRefused(log, refusal.Message);
            throw;
        }
    }

    // The public entry point above is the whole of this method's diagnostics:
    // one place that reports what opened or was refused, rather than a log call
    // beside every throw. Every refusal here is a RepositoryOpenException or a
    // KeyUnwrapFailedException by design, which is what makes that possible.
    private static async ValueTask<(OpenedRepository Repository, RepositoryReadAuthority Authority)> OpenForReadCoreAsync(
        IObjectStore store,
        Passphrase passphrase,
        CancellationToken cancellationToken)
    {
        Refuse(StoreAdmission.RefuseForReading(store.Capabilities));

        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(passphrase);

        var descriptor = await ReadDescriptorAsync(store, cancellationToken).ConfigureAwait(false);

        if (!TryDeriveReadAuthority(descriptor, passphrase, out var authority))
        {
            throw new KeyUnwrapFailedException(Strings.RepositoryLifecycle_PassphraseDoesNotReproduce);
        }

        try
        {
            var opened = new OpenedRepository(
                descriptor,
                RepositoryKeySet.FromWriteCredential(authority!.Credential),
                authority.Credential.Clone(),
                KeyGeneration.Zero,
                KeyGeneration.Zero,
                kdfBelowCreationMinimums: !descriptor.KdfParameters.ValidateCreationMinimums().IsValid,
                await ReadEffectiveFormatAsync(store, descriptor, authority.Credential, cancellationToken)
                    .ConfigureAwait(false));

            return (opened, authority);
        }
        catch
        {
            authority!.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Derives a read authority from a passphrase against a write-only
    /// descriptor and verifies it by public-key equality — the
    /// derive-and-compare gate clients run where the person typed
    /// (ADR-0042 §1, §4). False means the wrong passphrase; the authority is
    /// disposed and nulled.
    /// </summary>
    public static bool TryDeriveReadAuthority(
        RepositoryDescriptor descriptor, Passphrase passphrase, out RepositoryReadAuthority? authority)
    {
        ThrowHelper.ThrowIfNull(descriptor);
        ThrowHelper.ThrowIfNull(passphrase);

        return WriteOnlyDerivation.TryDeriveVerified(
            passphrase, descriptor.KdfParameters, descriptor.KdfSalt.Span, descriptor.SealingPublicKey.Span,
            out authority);
    }

    /// <summary>
    /// Turns an admission refusal into the exception a caller already handles
    /// for "this reader cannot use this repository" — because a store the
    /// engine cannot use is the same kind of answer: not damage, not a fault,
    /// a stated incapacity (ADR-0012).
    /// </summary>
    private static void Refuse(string? refusal)
    {
        if (refusal is not null)
        {
            throw new RepositoryOpenException(refusal);
        }
    }

    private static RepositoryDescriptor ParseDescriptorOrThrow(byte[] descriptorBytes) =>
        RepositoryDescriptorCodec.Parse(descriptorBytes) switch
        {
            DescriptorParseResult.Ok ok => ok.Descriptor,
            DescriptorParseResult.NotARepository => throw new RepositoryOpenException(Strings.RepositoryLifecycle_ObjectRepositoryFormatNotFallbackPlan),
            DescriptorParseResult.IntegrityFailure => throw new RepositoryOpenException(Strings.RepositoryLifecycle_DescriptorSDigestDoesNot),
            DescriptorParseResult.UnsupportedRequiredFeatures unsupported => throw new RepositoryOpenException(
                "The repository requires unimplemented features: " +
                string.Join(", ", unsupported.Features.Select(feature => $"0x{feature:x4}")) +
                " — refused, not guessed (specification 01 §3.2)."),
            DescriptorParseResult.FormatViolation violation => throw new RepositoryOpenException(violation.Message),
            var other => throw new RepositoryOpenException(Strings.FormatRepositoryLifecycle_UnrecognisedDescriptorParseOutcome(other)),
        };

    /// <summary>
    /// The version this repository <em>writes</em>, which is not always the
    /// version it was created at (specification 11 §5). The descriptor is
    /// written once and never rewritten — a destination commits an object it
    /// lacks and keeps the one it has, so a replacement descriptor would move
    /// the source alone — so an upgrade is an append-only signed record, and
    /// the two are read together. The answer is the highest <c>to_version</c>
    /// among records whose signature verifies and which name a version at or
    /// above the descriptor's; with none, the descriptor's own.
    /// </summary>
    /// <remarks>
    /// A record that fails verification is ignored rather than refused: an
    /// unverifiable claim about the format is a claim nobody made, and
    /// refusing to open the repository over a stranger's file would hand
    /// anyone who can write into an archive a denial of service. The same
    /// goes for one that does not decode.
    /// </remarks>
    public static async ValueTask<ushort> ReadEffectiveFormatAsync(
        IObjectStore store,
        RepositoryDescriptor descriptor,
        RepositoryWriteCredential credential,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(descriptor);
        ThrowHelper.ThrowIfNull(credential);

        var records = new List<ReadOnlyMemory<byte>>();

        await foreach (var entry in store
            .ListAsync(ObjectPrefix.Parse(FormatUpgradeRecordCodec.KeyPrefix), ListOptions.Default, cancellationToken)
            .ConfigureAwait(false))
        {
            if (await ReadWholeObjectAsync(store, entry.Key, cancellationToken).ConfigureAwait(false) is { } content)
            {
                records.Add(content);
            }
        }

        if (records.Count == 0)
        {
            // The common case, and worth not paying for: with nothing to
            // check there is no signer to derive, and every open pays this.
            return descriptor.FormatVersion;
        }

        using var signer = RepositorySigner.Create(credential, KeyGeneration.Zero);
        return FormatUpgradeRecordCodec.EffectiveVersion(
            descriptor.FormatVersion,
            records,
            decoded => signer.Verify(decoded.SignedBytes.Span, decoded.Signature.Span));
    }

    /// <summary>
    /// Records that this repository writes <paramref name="toVersion"/> from
    /// its next seal (specification 11 §5). Signed under the repository's
    /// <em>signing</em> key: an upgrade changes what the writer emits and
    /// destroys nothing, so it belongs to the authority that signs
    /// publications, not to the reclaim authority ADR-0055 split out for
    /// destruction — which is what lets a set-up installation upgrade without
    /// the passphrase, exactly as it publishes without one.
    /// </summary>
    /// <exception cref="InvalidOperationException">The repository is already at or above that version.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The version is newer than this build writes.</exception>
    /// <exception cref="IOException">The store refused the record.</exception>
    public static async ValueTask WriteFormatUpgradeAsync(
        IObjectStore store,
        RepositoryDescriptor descriptor,
        RepositoryWriteCredential credential,
        ushort toVersion,
        ReadOnlyMemory<byte> writerId,
        ulong upgradedAtUnixMilliseconds,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(descriptor);
        ThrowHelper.ThrowIfNull(credential);

        var effective = await ReadEffectiveFormatAsync(store, descriptor, credential, cancellationToken)
            .ConfigureAwait(false);

        if (toVersion == effective)
        {
            throw new InvalidOperationException(
                Strings.FormatRepositoryLifecycle_AlreadyAtFormatVersion(toVersion));
        }

        if (toVersion < effective)
        {
            throw new InvalidOperationException(
                Strings.FormatRepositoryLifecycle_UpgradeBelowEffectiveVersion(toVersion, effective));
        }

        // The record is the claim that the repository writes that format from
        // now on, and only a build that implements it can make the claim true.
        if (!FormatVersions.IsWritable(toVersion))
        {
            throw new ArgumentOutOfRangeException(
                nameof(toVersion),
                toVersion,
                Strings.FormatRepositoryLifecycle_UpgradeAboveThisBuild(toVersion, FormatLimits.LatestFormatVersion));
        }

        var record = new FormatUpgradeRecord(effective, toVersion, upgradedAtUnixMilliseconds, writerId);
        using var signer = RepositorySigner.Create(credential, KeyGeneration.Zero);
        var signature = signer.Sign(FormatUpgradeRecordCodec.EncodeForSigning(record));

        await PutWholeObjectAsync(
            store,
            ObjectKey.Parse(FormatUpgradeRecordCodec.KeyFor(toVersion)),
            FormatUpgradeRecordCodec.Encode(record, signature),
            cancellationToken).ConfigureAwait(false);
    }

    private static async ValueTask PutWholeObjectAsync(
        IObjectStore store,
        ObjectKey key,
        byte[] content,
        CancellationToken cancellationToken)
    {
        var result = await store.PutAsync(
            key,
            _ => ValueTask.FromResult<Stream>(new MemoryStream(content, writable: false)),
            PutConditions.IfNotExists,
            cancellationToken).ConfigureAwait(false);

        if (result.Outcome != PutOutcome.Created)
        {
            throw new IOException(Strings.FormatRepositoryLifecycle_StoreRefusedWith(key, result.Outcome));
        }
    }

    private static async ValueTask<byte[]?> ReadWholeObjectAsync(
        IObjectStore store,
        ObjectKey key,
        CancellationToken cancellationToken)
    {
        using var result = await store.OpenReadAsync(key, range: null, cancellationToken).ConfigureAwait(false);

        if (result.Outcome != OpenReadOutcome.Found)
        {
            return null;
        }

        using var memory = new MemoryStream();
        await result.Content!.CopyToAsync(memory, cancellationToken).ConfigureAwait(false);
        return memory.ToArray();
    }
}

/// <summary>A repository failed to open; the message carries the distinct finding.</summary>
public sealed class RepositoryOpenException : Exception
{
    /// <summary>Creates the exception.</summary>
    public RepositoryOpenException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with no detail.</summary>
    public RepositoryOpenException()
    {
    }

    /// <summary>Creates the exception with an inner cause.</summary>
    public RepositoryOpenException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
