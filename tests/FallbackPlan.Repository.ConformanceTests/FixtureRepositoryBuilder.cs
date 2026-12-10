using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Domain.Profiles;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Format.Compression;
using FallbackPlan.Repository.Format.Descriptor;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Index.Journal;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.ConformanceTests;

/// <summary>
/// Writes a complete, tiny repository of a given format version: descriptor
/// with the sealing public key and its required features, <b>no key object
/// anywhere</b> (FR-WOR-001), one sealed data blob, one metadata blob, a
/// standalone snapshot, an index delta, a two-record journal and, from format
/// 5, a checkpoint carrying the delta — the shared-sequence layout of
/// specification 08 §2. From format 6 the file keeps a flag in its manifest
/// (06 §4.1 key 11), and the tree holds a link that is a mount point (06 §4
/// key 14). From format 7 the snapshot is partial, and its one failure names
/// the file its tree holds, saying what stands there is what the snapshot
/// before held (06 §8.1 key 4). From format 9 every record's header states
/// no plaintext length and the metadata records are compressed where it
/// saves; the file's segments do not compress and are stored as they are.
/// From format 10 every record is padded to its frame's Padmé length but the
/// file's full segments, and its last segment is framed raw to be padded.
/// From format 11 the file carries a Linux access ACL granting an account
/// and a group by number, and the tree names both (06 §5 key 6). From format
/// 12 the data blob is stamped 12 and its writer seals every record's key
/// under one key agreement, each record's wrapping key derived with its
/// object (05 §2.2), and the metadata blob keeps stamp 9.
/// </summary>
/// <remarks>
/// One generator, one identity per fixture. It exists parameterised rather
/// than copied because the only thing a format-3 fixture changes is the
/// version it asks for — and a copy would let the two drift while both
/// claimed to describe the same sequence.
/// <para>
/// Nothing here is byte-reproducible and nothing is meant to be: a sealed
/// blob draws a fresh content key and a fresh ephemeral share per seal
/// (ADR-0042 §2), and a format-3 record draws a fresh nonce and share each
/// (ADR-0052 Amendment 1). What a committed fixture freezes is the READ
/// contract — those bytes were written once and every future reader must
/// keep opening them.
/// </para>
/// </remarks>
internal static class FixtureRepositoryBuilder
{
    /// <summary>The storage threshold a format-9 fixture's policy states and its metadata records are compressed under (10 §3).</summary>
    private const ushort MetadataThresholdPermille = 50;

    /// <summary>What distinguishes one fixture from another; everything else is shared.</summary>
    /// <param name="Passphrase">The fixture passphrase, published in the specification.</param>
    /// <param name="Repo">The repository identifier.</param>
    /// <param name="Writer">The writer identifier.</param>
    /// <param name="DeviceId">The snapshot's device identifier.</param>
    /// <param name="BackupSetId">The snapshot's backup-set identifier.</param>
    /// <param name="SnapshotId">The snapshot identifier.</param>
    /// <param name="Kdf">The deliberately cheap fixture KDF cost.</param>
    /// <param name="KdfSalt">The descriptor's public salt.</param>
    /// <param name="FormatVersion">The repository format the descriptor declares and the blobs are written for.</param>
    /// <param name="SpoolName">A directory name under the temp root, so two fixtures never share a spool.</param>
    internal sealed record Identity(
        string Passphrase,
        RepositoryId Repo,
        WriterId Writer,
        byte[] DeviceId,
        byte[] BackupSetId,
        byte[] SnapshotId,
        Argon2Parameters Kdf,
        byte[] KdfSalt,
        ushort FormatVersion,
        string SpoolName);

    /// <summary>The 200 000-byte deterministic file: concatenated SHA-256(BE64(i)).</summary>
    internal static byte[] FileContent()
    {
        var content = new byte[200_000];
        var counter = new byte[8];
        var offset = 0;
        for (ulong index = 0; offset < content.Length; index++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(counter, index);
            var digest = SHA256.HashData(counter);
            var take = Math.Min(digest.Length, content.Length - offset);
            digest.AsSpan(0, take).CopyTo(content.AsSpan(offset));
            offset += take;
        }

        return content;
    }

    internal const ulong CreatedAt = 1_722_600_000_000;

    /// <summary>The format-8 fixture's file of two reference runs.</summary>
    internal const string RunsFileName = "fixture-runs.bin";

    /// <summary>The one-byte holes between the runs file's two segments: the first run, with its segment, full.</summary>
    internal const int RunsFileHoles = ReferenceRunCodec.MaxPieces - 1;

    /// <summary>The fixture's segment size, which the runs file's two segments are.</summary>
    internal const int SegmentBytes = 64 * 1024;

    /// <summary>
    /// The format-8 fixture's runs file: <see cref="FileContent"/>'s first
    /// segment, <see cref="RunsFileHoles"/> zeroes, and its second segment.
    /// </summary>
    internal static byte[] RunsFileContent()
    {
        var content = FileContent();
        return [.. content.AsSpan(0, SegmentBytes), .. new byte[RunsFileHoles], .. content.AsSpan(SegmentBytes, SegmentBytes)];
    }

    /// <summary>Where the format-6 fixture's junction leads.</summary>
    internal const string JunctionTarget = "C:\\FixtureFolder";

    /// <summary>The extended attribute a Linux file's access ACL is kept in (06 §4.1 key 8).</summary>
    internal const string AccessAclName = "system.posix_acl_access";

    /// <summary>The uid the format-11 fixture's ACL grants by a named-user entry.</summary>
    internal const uint AclAccountNumber = 1001;

    /// <summary>The gid the format-11 fixture's ACL grants by a named-group entry.</summary>
    internal const uint AclGroupNumber = 1002;

    /// <summary>What the format-11 fixture's tree names <see cref="AclAccountNumber"/>.</summary>
    internal const string AclAccountName = "fixture-user";

    /// <summary>What the format-11 fixture's tree names <see cref="AclGroupNumber"/>.</summary>
    internal const string AclGroupName = "fixture-group";

    /// <summary>
    /// The format-11 fixture's ACL, as <c>system.posix_acl_access</c> holds
    /// it, with the account and group it grants given these numbers: the
    /// owner reads and writes, the named account and group read, the mask
    /// lets them, and everyone else nothing.
    /// </summary>
    internal static byte[] AccessAcl(uint account, uint group) => Xattr.Acl(
        (Xattr.AclUserObject, 6, Xattr.AclUndefinedId),
        (Xattr.AclUser, 4, account),
        (Xattr.AclGroupObject, 4, Xattr.AclUndefinedId),
        (Xattr.AclGroup, 4, group),
        (Xattr.AclMask, 4, Xattr.AclUndefinedId),
        (Xattr.AclOther, 0, Xattr.AclUndefinedId));

    internal static byte[] Salt(byte fill) => [.. Enumerable.Repeat(fill, 32)];

    /// <summary>The full authority a fixture's passphrase derives.</summary>
    internal static RepositoryReadAuthority DeriveAuthority(Identity identity)
    {
        using var passphrase = Crypto.Passphrase.Create(identity.Passphrase);
        return WriteOnlyDerivation.Derive(passphrase, identity.Kdf, identity.KdfSalt, KdfValidationMode.OpenRepository);
    }

    /// <summary>The required features a descriptor of this version declares.</summary>
    private static ushort[] RequiredFeaturesFor(ushort formatVersion)
    {
        List<ushort> features = [RepositoryDescriptorCodec.FeatureSealedDataPlane];
        if (FormatVersions.HasRelocatableRecords(formatVersion))
        {
            features.Add(RepositoryDescriptorCodec.FeatureReclaimAuthority);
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

    /// <summary>Generates the complete fixture store under <paramref name="rootDirectory"/>.</summary>
    internal static async Task GenerateAsync(Identity identity, string rootDirectory, CancellationToken cancellationToken)
    {
        var store = new LocalFileSystemObjectStore(rootDirectory);
        using var authority = DeriveAuthority(identity);
        using var keys = RepositoryKeySet.FromWriteCredential(authority.Credential);
        using var credential = authority.Credential.Clone();
        using var objectIds = new ObjectIdDeriver(credential.ContentIdKey.ToArray());
        using var storeKeys = new StoreBlobKeyDeriver(credential.KeyIdKey.ToArray());
        var spool = Path.Combine(Path.GetTempPath(), identity.SpoolName, Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(spool);

        try
        {
            // Descriptor only — a write-only repository stores no key object
            // (FR-WOR-001): the sealing public key in the descriptor is the
            // verifier, and the salt and parameters are what a restore
            // re-derives from.
            await PutAsync(store, ObjectKey.Parse("repository-format"),
                RepositoryDescriptorCodec.Serialize(new RepositoryDescriptor(
                    identity.Repo, identity.FormatVersion,
                    RequiredFeatures: RequiredFeaturesFor(identity.FormatVersion), OptionalFeatures: [],
                    identity.Kdf, identity.KdfSalt, CreatedAt, "fallbackplan-fixture/1.0", UnstableFormat: true,
                    authority.Credential.SealingPublicKey.ToArray())),
                cancellationToken).ConfigureAwait(false);

            // Shared-sequence layout (08 §2): 1 intent · 2 sealed data blob ·
            // 3 metadata blob · 4 standalone snapshot · 5 delta · 6 retirement
            // · 7 checkpoint, at format 5 only.
            var dataBlobId = BlobId.FromWriterCounter(identity.Writer, 2);
            var metaBlobId = BlobId.FromWriterCounter(identity.Writer, 3);

            await PublishJournalAsync(store, identity, credential, objectIds, sequence: 1,
                new JournalPayload.WriteIntent(
                    identity.BackupSetId, [dataBlobId, metaBlobId], 3_600_000, 5, IntentPurpose.Backup),
                Salt(0xE5), cancellationToken).ConfigureAwait(false);

            // --- sealed data blob (counter 2): content sealed to the
            // repository public key — one key for the blob in format 2, one
            // per record from format 3, each under an agreement of its own
            // until format 12 seals them all under the blob's one — with the
            // footer, the structure plane, under the METADATA class key in
            // all (ADR-0042 §2). The writer takes the construction from the
            // stamp it is given.
            var content = FileContent();
            var references = new List<SegmentReference>();
            var entries = new List<IndexEntry>();
            var blobDigests = new List<ReadOnlyMemory<byte>>();
            var blobMerkleRoots = new List<ReadOnlyMemory<byte>>();

            var structureKey = keys.DeriveClassKey(BlobClass.Metadata, KeyGeneration.Zero);
            var dataWriter = BlobWriter.CreateSealed(
                identity.Repo, identity.Writer, KeyGeneration.Zero, structureKey, keys.SealingPublicKey, blobCounter: 2,
                EncryptionProfile.Aes256GcmV1, BlobWriteProfile.LocalDefault, spool,
                FormatVersions.ContainerVersion(identity.FormatVersion, dataClass: true), Salt(0xE1),
                padRecords: FormatVersions.HasPaddedRecords(identity.FormatVersion));

            for (var offset = 0; offset < content.Length; offset += 64 * 1024)
            {
                var length = Math.Min(64 * 1024, content.Length - offset);
                var plaintext = content.AsMemory(offset, length);
                var objectId = objectIds.Derive(ObjectType.SegmentRecord, ContentHasher.Hash(plaintext.Span));

                await dataWriter.AppendRecordAsync(
                    ObjectType.SegmentRecord, objectId, CompressionProfile.None, (ulong)length, plaintext, cancellationToken)
                    .ConfigureAwait(false);
                references.Add(new SegmentReference(offset, length, objectId));
            }

            await SealAndUploadAsync(store, storeKeys, dataWriter, entries, blobDigests, blobMerkleRoots, cancellationToken).ConfigureAwait(false);

            // --- metadata blob (counter 3): the structure plane, which is
            // what keeps the hub able to browse and plan without content.
            var metadataKey = keys.DeriveClassKey(BlobClass.Metadata, KeyGeneration.Zero);
            var metaWriter = BlobWriter.Create(
                identity.Repo, identity.Writer, KeyGeneration.Zero, BlobClass.Metadata, metadataKey, blobCounter: 3,
                EncryptionProfile.Aes256GcmV1, BlobWriteProfile.LocalDefault, spool,
                FormatVersions.ContainerVersion(identity.FormatVersion, dataClass: false), Salt(0xE2),
                padRecords: FormatVersions.HasPaddedRecords(identity.FormatVersion));

            var fileVersion = new FileVersionManifest
            {
                EntryKind = EntryKind.File,
                Name = "fixture.bin"u8.ToArray(),
                NameNormalisation = NameNormalisation.Nfc,
                LogicalLength = (ulong)content.Length,
                SegmentReferences = references,
                WholeFileHash = SHA256.HashData(content),
                SegmentationProfile = SegmentationProfile.FixedV1.Value,
                // A flag rides only at format 6 (06 §4.1 key 11): a reader
                // that predates it refuses a manifest carrying it.
                Metadata = new EntryMetadata
                {
                    ModifiedAt = CreatedAt,
                    FileFlags = FormatVersions.HasFileFlagsAndLinkForms(identity.FormatVersion)
                        ? FileFlagBits.NoDump
                        : FileFlagBits.None,

                    // An ACL naming accounts by number is what a format-11
                    // tree names, and only the format-11 fixture's file may
                    // carry one: the earlier fixtures' read contracts were
                    // frozen without it.
                    ExtendedAttributes = FormatVersions.HasAccountNames(identity.FormatVersion)
                        ? [new ExtendedAttributeEntry(
                            System.Text.Encoding.UTF8.GetBytes(AccessAclName), AccessAcl(AclAccountNumber, AclGroupNumber))]
                        : [],
                },
            };
            var fileVersionId = await AppendManifestAsync(
                identity.FormatVersion, metaWriter, objectIds, ObjectType.FileVersionManifest,
                FileVersionManifestCodec.Encode(fileVersion), cancellationToken).ConfigureAwait(false);

            List<TreeEntry> treeEntries = [new TreeEntry("fixture.bin"u8.ToArray(), fileVersionId, EntryKind.File)];
            if (FormatVersions.HasFileFlagsAndLinkForms(identity.FormatVersion))
            {
                // A Windows junction, which a format-6 manifest names as a
                // mount point (06 §4 key 14). Its name sorts before the file's.
                var junction = new FileVersionManifest
                {
                    EntryKind = EntryKind.Symlink,
                    Name = "fixture-junction"u8.ToArray(),
                    NameNormalisation = NameNormalisation.Nfc,
                    LogicalLength = 0,
                    SegmentReferences = [],
                    WholeFileHash = SHA256.HashData([]),
                    SegmentationProfile = SegmentationProfile.FixedV1.Value,
                    Metadata = new EntryMetadata { ModifiedAt = CreatedAt },
                    LinkTarget = System.Text.Encoding.UTF8.GetBytes(JunctionTarget),
                    LinkForm = LinkForm.MountPoint,
                };
                var junctionId = await AppendManifestAsync(
                    identity.FormatVersion, metaWriter, objectIds, ObjectType.FileVersionManifest,
                    FileVersionManifestCodec.Encode(junction), cancellationToken).ConfigureAwait(false);
                treeEntries.Insert(0, new TreeEntry("fixture-junction"u8.ToArray(), junctionId, EntryKind.Symlink));
            }

            // A large file's references in reference runs ride only at format
            // 8 (ADR-0202): a reader that predates them refuses the repository
            // by its feature. The file reuses the first two segments, so the
            // runs are all it adds: the first is the first segment and every
            // hole, full, and the second is the second segment.
            if (FormatVersions.HasReferenceRuns(identity.FormatVersion))
            {
                var secondStart = (ulong)SegmentBytes + RunsFileHoles;
                ReferenceRun[] runs =
                [
                    new ReferenceRun
                    {
                        Start = 0,
                        Length = secondStart,
                        SegmentReferences = [references[0]],
                        SparseExtents = [.. Enumerable.Range(0, RunsFileHoles).Select(hole => new SparseExtent((ulong)SegmentBytes + (ulong)hole, 1))],
                    },
                    new ReferenceRun
                    {
                        Start = secondStart,
                        Length = SegmentBytes,
                        SegmentReferences = [new SegmentReference((long)secondStart, SegmentBytes, references[1].ObjectId)],
                    },
                ];
                List<ObjectId> runIds = [];
                foreach (var run in runs)
                {
                    runIds.Add(await AppendManifestAsync(
                        identity.FormatVersion, metaWriter, objectIds, ObjectType.ReferenceRun, ReferenceRunCodec.Encode(run), cancellationToken)
                        .ConfigureAwait(false));
                }

                var runsFile = new FileVersionManifest
                {
                    EntryKind = EntryKind.File,
                    Name = System.Text.Encoding.UTF8.GetBytes(RunsFileName),
                    NameNormalisation = NameNormalisation.Nfc,
                    LogicalLength = secondStart + SegmentBytes,
                    SegmentReferences = [],
                    ReferenceRuns = runIds,
                    WholeFileHash = SHA256.HashData(RunsFileContent()),
                    SegmentationProfile = SegmentationProfile.FixedV1.Value,
                    Metadata = new EntryMetadata { ModifiedAt = CreatedAt },
                };
                var runsFileId = await AppendManifestAsync(
                    identity.FormatVersion, metaWriter, objectIds, ObjectType.FileVersionManifest,
                    FileVersionManifestCodec.Encode(runsFile), cancellationToken).ConfigureAwait(false);
                treeEntries.Add(new TreeEntry(runsFile.Name, runsFileId, EntryKind.File));
            }

            // A tree's entries are in the raw bytes of their names (06 §5).
            treeEntries.Sort(static (left, right) => left.Name.Span.SequenceCompareTo(right.Name.Span));

            var tree = new TreeManifest
            {
                Entries = treeEntries,
                Name = "/"u8.ToArray(),
                NameNormalisation = NameNormalisation.Nfc,
                Metadata = EntryMetadata.Empty,

                // Key 6 rides only at format 11 (06 §5.1): a reader that
                // predates it refuses a tree carrying it. It names each
                // number the file's ACL grants, in the order the product's
                // writer lists them.
                AccountNames = FormatVersions.HasAccountNames(identity.FormatVersion)
                    ? [.. MetadataRules.NumberedAccountsOf(fileVersion.Metadata)
                        .Select(account => AccountName.Posix(account.Kind, account.Number, FixtureNameOf(account.Kind)))]
                    : null,
            };
            var treeId = await AppendManifestAsync(
                identity.FormatVersion, metaWriter, objectIds, ObjectType.TreeManifest,
                TreeManifestCodec.Encode(tree), cancellationToken).ConfigureAwait(false);

            var policy = new PolicyManifest
            {
                SegmentationProfile = SegmentationProfile.FixedV1.Value,
                SegmentSizeOrTarget = 64 * 1024,
                CompressionProfile = FormatVersions.HasUnstatedRecordLengths(identity.FormatVersion)
                    ? CompressionProfile.ZstdV1.Value
                    : CompressionProfile.None.Value,
                CompressionThresholdPermille = FormatVersions.HasUnstatedRecordLengths(identity.FormatVersion)
                    ? MetadataThresholdPermille
                    : (ushort)0,
                EncryptionProfile = EncryptionProfile.Aes256GcmV1.Value,
                BlobTargetSize = (ulong)BlobWriteProfile.LocalDefault.TargetSizeBytes,
                BlobMaxSize = (ulong)BlobWriteProfile.LocalDefault.MaximumSizeBytes,
                BlobMaxRecordCount = (uint)BlobWriteProfile.LocalDefault.MaximumRecordCount,
                DedupTrustDomain = 1,
            };
            var policyId = await AppendManifestAsync(
                identity.FormatVersion, metaWriter, objectIds, ObjectType.PolicyManifest,
                PolicyManifestCodec.Encode(policy), cancellationToken).ConfigureAwait(false);

            // A failure that says what stands in its place rides only at
            // format 7 (06 §8.1 key 4): a reader that predates it refuses an
            // error manifest carrying it.
            ObjectId? errorId = null;
            if (FormatVersions.HasStandInFailures(identity.FormatVersion))
            {
                var errors = new ErrorManifest(
                [
                    new CaptureFailure(
                        ["fixture.bin"u8.ToArray()],
                        CaptureFailureReason.IoError,
                        "online-only, and fetching it failed: the fixture's provider; the version backed up earlier stands in its place",
                        StandsIn: true),
                ]);
                errorId = await AppendManifestAsync(
                    identity.FormatVersion, metaWriter, objectIds, ObjectType.ErrorManifest,
                    ErrorManifestCodec.Encode(errors), cancellationToken).ConfigureAwait(false);
            }

            var snapshot = new SnapshotManifest
            {
                SnapshotId = identity.SnapshotId,
                DeviceId = identity.DeviceId,
                BackupSetId = identity.BackupSetId,
                CaptureStartedAt = CreatedAt,
                CaptureCompletedAt = CreatedAt + 1_000,
                RootTree = treeId,
                PolicyManifest = policyId,
                ConsistencyMethod = 1,
                CaptureStatus = (byte)(errorId is null ? 1 : 2),
                ErrorManifest = errorId,
                SourceFilesystem = new SourceFilesystem(true, true, "fixture"),
                PublicationGeneration = 0,
                ClientVersion = "fallbackplan-fixture/1.0",
            };
            byte[] encodedSnapshot;
            using (var signer = RepositorySigner.Create(credential, KeyGeneration.Zero))
            {
                encodedSnapshot = SnapshotManifestCodec.Encode(
                    snapshot, signer.Sign(SnapshotManifestCodec.EncodeForSigning(snapshot)));
            }

            var snapshotObjectId = await AppendManifestAsync(
                identity.FormatVersion, metaWriter, objectIds, ObjectType.SnapshotManifest, encodedSnapshot, cancellationToken)
                .ConfigureAwait(false);

            await SealAndUploadAsync(store, storeKeys, metaWriter, entries, blobDigests, blobMerkleRoots, cancellationToken).ConfigureAwait(false);

            // --- standalone snapshot (counter 4). Format 1 in every
            // repository, format 3 included: a standalone record is never in
            // a blob and never relocated (ADR-0052 Amendment 1).
            await PutAsync(store, MetadataStoreKeys.Snapshot(identity.DeviceId, identity.BackupSetId, identity.SnapshotId),
                StandaloneRecordCipher.Seal(
                    identity.Repo, metadataKey, KeyGeneration.Zero, identity.Writer, counter: 4,
                    ObjectType.SnapshotManifest, snapshotObjectId, encodedSnapshot, Salt(0xE3)),
                cancellationToken).ConfigureAwait(false);

            // --- index delta (sequence 5) ---------------------------------
            var deltaId = DeltaId.FromBytes(Enumerable.Repeat((byte)0xDB, 16).ToArray());
            var delta = new IndexDelta
            {
                WriterId = identity.Writer,
                Sequence = 5,
                Generation = 0,
                CoveredBlobIds = [dataBlobId, metaBlobId],
                CoveredBlobDigests = blobDigests,

                // Key 11 rides only at format 3 and above (07 §2.3): a
                // reader that predates it refuses a delta carrying it, and
                // such a reader is entitled to read the format-2 fixture.
                CoveredBlobMerkleRoots =
                    FormatVersions.HasRelocatableRecords(identity.FormatVersion) ? blobMerkleRoots : [],

                // Key 12 rides only at format 4 (07 §2, ADR-0096), on the same
                // terms: the repository's first delta is at index generation 1.
                IndexGeneration = FormatVersions.HasIndexGenerations(identity.FormatVersion) ? 1 : null,
                Entries = entries,
            };
            byte[] storedDelta;
            using (var signer = RepositorySigner.Create(credential, KeyGeneration.Zero))
            {
                storedDelta = IndexDeltaCodec.Encode(delta, signer.Sign(IndexDeltaCodec.EncodeForSigning(delta)));
            }

            var sealedDelta = StandaloneRecordCipher.Seal(
                identity.Repo, metadataKey, KeyGeneration.Zero, identity.Writer, counter: 5,
                ObjectType.IndexDelta, objectIds.Derive(ObjectType.IndexDelta, ContentHasher.Hash(storedDelta)),
                storedDelta, Salt(0xE4));
            await PutAsync(store, MetadataStoreKeys.IndexDelta(0, deltaId), sealedDelta, cancellationToken)
                .ConfigureAwait(false);

            // --- intent retirement (sequence 6) ---------------------------
            await PublishJournalAsync(store, identity, credential, objectIds, sequence: 6,
                new JournalPayload.IntentRetirement(1, IntentOutcome.Completed),
                Salt(0xE6), cancellationToken).ConfigureAwait(false);

            // --- checkpoint (sequence 7), format 5 only ---------------------
            // It carries the delta's sealed object exactly as stored (07 §5
            // key 10), so a reader opens the copy as it would the object at
            // the delta's key, and a reader that predates the form would
            // refuse key 10 outright.
            if (FormatVersions.HasDeltaCheckpoints(identity.FormatVersion))
            {
                var checkpoint = new Checkpoint
                {
                    Generation = 0,
                    WriterId = identity.Writer,
                    SubsumedDeltaIds = [deltaId],
                    SubsumedDeltas = [sealedDelta],
                };
                byte[] storedCheckpoint;
                using (var signer = RepositorySigner.Create(credential, KeyGeneration.Zero))
                {
                    storedCheckpoint = CheckpointCodec.Encode(
                        checkpoint, signer.Sign(CheckpointCodec.EncodeForSigning(checkpoint)));
                }

                var checkpointId = CheckpointId.FromBytes(Enumerable.Repeat((byte)0xCB, 16).ToArray());
                await PutAsync(store, MetadataStoreKeys.IndexCheckpoint(0, checkpointId),
                    StandaloneRecordCipher.Seal(
                        identity.Repo, metadataKey, KeyGeneration.Zero, identity.Writer, counter: 7,
                        ObjectType.IndexCheckpoint,
                        objectIds.Derive(ObjectType.IndexCheckpoint, ContentHasher.Hash(storedCheckpoint)),
                        storedCheckpoint, Salt(0xE7)),
                    cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            if (Directory.Exists(spool))
            {
                Directory.Delete(spool, recursive: true);
            }
        }
    }

    private static string FixtureNameOf(AccountNameKind kind) =>
        kind == AccountNameKind.LinuxAccount ? AclAccountName : AclGroupName;

    private static async Task PublishJournalAsync(
        LocalFileSystemObjectStore store,
        Identity identity,
        RepositoryWriteCredential credential,
        ObjectIdDeriver objectIds,
        ulong sequence,
        JournalPayload payload,
        byte[] blobSalt,
        CancellationToken cancellationToken)
    {
        var kind = payload switch
        {
            JournalPayload.WriteIntent => JournalRecordKind.WriteIntent,
            JournalPayload.IntentExtension => JournalRecordKind.IntentExtension,
            JournalPayload.IntentRetirement => JournalRecordKind.IntentRetirement,
            _ => JournalRecordKind.Audit,
        };
        var record = new JournalRecord(kind, identity.Writer, sequence, CreatedAt, payload);

        byte[] stored;
        using (var signer = RepositorySigner.Create(credential, KeyGeneration.Zero))
        {
            stored = JournalRecordCodec.Encode(record, signer.Sign(JournalRecordCodec.EncodeForSigning(record)));
        }

        var metadataKey = credential.DeriveMetadataKey(KeyGeneration.Zero);
        try
        {
            await PutAsync(store, MetadataStoreKeys.Journal(identity.Writer, sequence),
                StandaloneRecordCipher.Seal(
                    identity.Repo, metadataKey, KeyGeneration.Zero, identity.Writer, sequence,
                    ObjectType.JournalRecord, objectIds.Derive(ObjectType.JournalRecord, ContentHasher.Hash(stored)),
                    stored, blobSalt),
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(metadataKey);
        }
    }

    // From format 9 a metadata record is compressed where the threshold says
    // it saves, as the product's are (10 §6), so the fixture holds records
    // whose plaintext length only the footer and their own frames state. Below
    // it every record stays as it is, which is what the committed fixtures of
    // those formats hold.
    private static async ValueTask<ObjectId> AppendManifestAsync(
        ushort formatVersion,
        BlobWriter writer,
        ObjectIdDeriver objectIds,
        ObjectType objectType,
        byte[] encoded,
        CancellationToken cancellationToken)
    {
        var objectId = objectIds.Derive(objectType, ContentHasher.Hash(encoded));
        var profile = CompressionProfile.None;
        ReadOnlyMemory<byte> stored = encoded;
        if (FormatVersions.HasUnstatedRecordLengths(formatVersion))
        {
            using var codec = new ZstdSegmentCodec(level: 3, FormatLimits.MaxMetadataObjectSize);
            var frame = new byte[encoded.Length];
            if (codec.TryCompressForStorage(encoded, MetadataThresholdPermille, frame, out var written))
            {
                profile = CompressionProfile.ZstdV1;
                stored = frame.AsMemory(0, written);
            }
        }

        await writer.AppendRecordAsync(objectType, objectId, profile, (ulong)encoded.Length, stored, cancellationToken)
            .ConfigureAwait(false);
        return objectId;
    }

    private static async Task SealAndUploadAsync(
        LocalFileSystemObjectStore store,
        StoreBlobKeyDeriver storeKeys,
        BlobWriter writer,
        List<IndexEntry> entries,
        List<ReadOnlyMemory<byte>> digests,
        List<ReadOnlyMemory<byte>> merkleRoots,
        CancellationToken cancellationToken)
    {
        var sealedBlob = await writer.SealAsync(cancellationToken).ConfigureAwait(false);
        await using (sealedBlob.ConfigureAwait(false))
        {
            foreach (var entry in sealedBlob.RecordTable)
            {
                entries.Add(new IndexEntry(
                    entry.ObjectId, sealedBlob.BlobId, entry.PhysicalOffset, entry.StoredLength,
                    entry.CompressionProfileValue, entry.EncryptionProfileValue, IndexEntryType.Insertion));
            }

            // The two commitments the delta publishes over this blob
            // (07 §2.2, §2.3), collected in the order the covered-blob array
            // is built so the arrays stay parallel by construction.
            digests.Add(sealedBlob.Digest.ToArray());
            merkleRoots.Add(sealedBlob.MerkleRoot.ToArray());

            var storeKey = BlobStoreKeys.ForBlob(sealedBlob.BlobClass, storeKeys.Derive(sealedBlob.BlobId));
            var result = await store.PutAsync(
                storeKey, sealedBlob.OpenContentAsync, PutConditions.IfNotExists, cancellationToken).ConfigureAwait(false);

            if (result.Outcome != PutOutcome.Created)
            {
                throw new InvalidOperationException($"Fixture blob put returned {result.Outcome}.");
            }
        }
    }

    private static async Task PutAsync(
        LocalFileSystemObjectStore store, ObjectKey key, byte[] bytes, CancellationToken cancellationToken)
    {
        var result = await store.PutAsync(
            key,
            _ => ValueTask.FromResult<Stream>(new MemoryStream(bytes)),
            PutConditions.IfNotExists,
            cancellationToken).ConfigureAwait(false);

        if (result.Outcome != PutOutcome.Created)
        {
            throw new InvalidOperationException($"Fixture put of {key.Value} returned {result.Outcome}.");
        }
    }
}
