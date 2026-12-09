namespace FallbackPlan.Domain;

/// <summary>
/// The repository format versions this implementation knows, and the
/// questions the code asks of one (specification 00 §5;
/// [ADR-0052](../../docs/adr/0052-relocatable-records-format-v3.md)
/// Amendment 1). Every site that used to compare a version against one
/// number asks a named question here instead, so that admitting a third
/// version is a change to one file rather than a hunt for every
/// <c>&gt;=</c>.
/// </summary>
public static class FormatVersions
{
    /// <summary>
    /// The symmetric container stamp: a format-2 repository's metadata blobs
    /// and every standalone record (ADR-0014 Amendment 1). Not a repository
    /// format a descriptor may carry — format 1 is withdrawn.
    /// </summary>
    public const ushort Symmetric = 1;

    /// <summary>Format 2: file content sealed to the repository's public key per blob (ADR-0042).</summary>
    public const ushort SealedDataPlane = 2;

    /// <summary>
    /// Format 3: a sealed record stops encoding where it lives — its key is
    /// the object's, its nonce is carried, its associated data omits the
    /// ordinal, and a data record's sealed key rides its own prefix (ADR-0052).
    /// </summary>
    public const ushort RelocatableRecords = 3;

    /// <summary>
    /// Format 4: every delta carries an index generation, one more than the
    /// highest its writer had seen, and entries rank by it (07 §2 key 12,
    /// §3). Records and blobs are format 3's (ADR-0096).
    /// </summary>
    public const ushort IndexGenerations = 4;

    /// <summary>
    /// Format 5: a checkpoint carries the deltas it subsumes as their stored
    /// objects (07 §5 key 10), and a loader reads a carried delta from the
    /// checkpoint rather than from its key. Deltas are format 4's, records
    /// and blobs format 3's (ADR-0097).
    /// </summary>
    public const ushort DeltaCheckpoints = 5;

    /// <summary>
    /// Format 6: a manifest may keep a file's or a folder's flags (06 §4.1
    /// key 11) and say that a link is a mount point (06 §4 key 14). The index
    /// is format 5's, records and blobs format 3's (ADR-0184).
    /// </summary>
    public const ushort FileFlagsAndLinkForms = 6;

    /// <summary>
    /// Format 7: a capture failure may say that what stands at its path is
    /// what the snapshot before held there (06 §8.1 key 4). Manifests are
    /// format 6's, the index format 5's, records and blobs format 3's
    /// (ADR-0197).
    /// </summary>
    public const ushort StandInFailures = 7;

    /// <summary>
    /// Format 8: a large file's segment references and holes may be written in
    /// reference runs, objects of type <c>0x12</c> its version manifest lists
    /// in key 15 (06 §4, ADR-0202). Failures are format 7's, manifests
    /// otherwise format 6's, the index format 5's, records and blobs format
    /// 3's.
    /// </summary>
    public const ushort ReferenceRuns = 8;

    /// <summary>
    /// Format 9: a record's cleartext header states no plaintext length — its
    /// <c>logical_length</c> is zero — and a read takes the length from what
    /// an authenticated source states: the footer's sealed record table, or
    /// the content size of the zstd frame the record holds (04 §2.1, 10
    /// §4.1; ADR-0223). Its containers are stamped 9, because the stamp is
    /// associated data and the header rule follows it. Everything else is
    /// format 8's.
    /// </summary>
    public const ushort UnstatedRecordLengths = 9;

    /// <summary>
    /// Format 10: a writer stores every record it frames in a blob under
    /// <c>zstd-padme-v1</c>, its stored length padded to a Padmé length, so
    /// that records of nearby lengths show a store one length (10 §4.2;
    /// ADR-0224). Its containers are format 9's: a padded record says so by
    /// its compression profile, and a reader frames it as any other.
    /// Everything else is format 9's.
    /// </summary>
    public const ushort PaddedRecords = 10;

    /// <summary>
    /// Format 11: a tree manifest may name, in key 6, the accounts its
    /// entries' access lists name by number, a uid or gid by its number and
    /// a Windows account by its SID (06 §5; ADR-0234). Its records and
    /// containers are format 10's. Everything else is format 10's.
    /// </summary>
    public const ushort AccountNames = 11;

    /// <summary>
    /// Format 12: a writer makes one X25519 key agreement for the records of
    /// a data blob it seals, and derives each record's wrapping key from it
    /// with the record's object identifier in the HKDF info, where formats 3
    /// to 11 make an agreement a record (05 §2.2; ADR-0235). Its data blobs
    /// are stamped 12, because which derivation a share takes is the
    /// container's to say; its metadata blobs, whose records seal no key,
    /// keep stamp 9. Everything else is format 11's.
    /// </summary>
    public const ushort BlobSealingAgreements = 12;

    /// <summary>Whether a descriptor's version is one this implementation reads.</summary>
    public static bool IsReadable(ushort formatVersion) =>
        formatVersion is >= SealedDataPlane and <= FormatLimits.LatestFormatVersion;

    /// <summary>
    /// Whether this implementation may write a repository whose effective
    /// version is <paramref name="formatVersion"/>: one it implements
    /// (specification 11 §5.3). A repository a newer build upgraded past
    /// <see cref="FormatLimits.LatestFormatVersion"/> is still read, because
    /// every object declares its own container and every index object its own
    /// keys, but what an object written at that version must carry is the
    /// newer build's to say.
    /// </summary>
    public static bool IsWritable(ushort formatVersion) =>
        formatVersion is >= SealedDataPlane and <= FormatLimits.LatestFormatVersion;

    /// <summary>
    /// Whether a blob of this version and class carries one sealed content
    /// key in its envelope for every record in it (05 §2.1) — format 2's data
    /// blobs, and nothing else.
    /// </summary>
    public static bool SealsContentPerBlob(ushort formatVersion, bool dataClass) =>
        formatVersion == SealedDataPlane && dataClass;

    /// <summary>
    /// Whether a blob of this version and class carries a sealed key in each
    /// record's prefix (05 §2.2) — format 3's data blobs.
    /// </summary>
    public static bool SealsContentPerRecord(ushort formatVersion, bool dataClass) =>
        formatVersion >= RelocatableRecords && dataClass;

    /// <summary>Whether a blob's record payloads are sealed to the public key at all, however carried.</summary>
    public static bool SealsContent(ushort formatVersion, bool dataClass) =>
        SealsContentPerBlob(formatVersion, dataClass) || SealsContentPerRecord(formatVersion, dataClass);

    /// <summary>
    /// Whether a container's records are format-3 records: keyed to the
    /// object, nonce carried in the prefix, 51-byte associated data (04 §2–§4).
    /// </summary>
    public static bool HasRelocatableRecords(ushort formatVersion) => formatVersion >= RelocatableRecords;

    /// <summary>
    /// Whether a writer at this version stamps each delta with an index
    /// generation (07 §2 key 12). Below format 4 it must not: a reader that
    /// predates the key refuses a delta carrying it.
    /// </summary>
    public static bool HasIndexGenerations(ushort formatVersion) => formatVersion >= IndexGenerations;

    /// <summary>
    /// Whether a writer at this version may publish a checkpoint carrying
    /// deltas (07 §5 key 10). Below format 5 it must not: a reader that
    /// predates the key refuses the checkpoint and reports it as damage.
    /// </summary>
    public static bool HasDeltaCheckpoints(ushort formatVersion) => formatVersion >= DeltaCheckpoints;

    /// <summary>
    /// Whether a writer at this version may keep a file's flags in a manifest
    /// (06 §4.1 key 11) or name a link a mount point (06 §4 key 14). Below
    /// format 6 it must not: a reader that predates the keys refuses the
    /// manifest and reports it as damage.
    /// </summary>
    public static bool HasFileFlagsAndLinkForms(ushort formatVersion) => formatVersion >= FileFlagsAndLinkForms;

    /// <summary>
    /// Whether a writer at this version may say, in a capture failure, that
    /// what stands at its path is what the snapshot before held there (06
    /// §8.1 key 4). Below format 7 it must not: a reader that predates the key
    /// refuses the error manifest and reports it as damage.
    /// </summary>
    public static bool HasStandInFailures(ushort formatVersion) => formatVersion >= StandInFailures;

    /// <summary>
    /// Whether a writer at this version may write a reference run, or a
    /// manifest listing runs (06 §4 key 15). Below format 8 it must not: a
    /// reader that predates them refuses the manifest's key and the run's type.
    /// </summary>
    public static bool HasReferenceRuns(ushort formatVersion) => formatVersion >= ReferenceRuns;

    /// <summary>
    /// Whether a container of this stamp frames its records with a header
    /// that states no plaintext length (04 §2.1). Asked of a container's stamp
    /// and not a repository's version: a repository upgraded to format 9
    /// still holds format-3 containers, whose headers state theirs.
    /// </summary>
    public static bool HasUnstatedRecordLengths(ushort containerVersion) => containerVersion >= UnstatedRecordLengths;

    /// <summary>
    /// Whether a writer for a repository at this version pads every record it
    /// frames (10 §4.2). Asked of a repository's version, not a container's
    /// stamp: format 10's containers are stamped 9, and a repository upgraded
    /// to 10 keeps the records it wrote before unpadded.
    /// </summary>
    public static bool HasPaddedRecords(ushort formatVersion) => formatVersion >= PaddedRecords;

    /// <summary>
    /// Whether a writer at this version may name, in a tree manifest's key 6,
    /// the accounts its entries' access lists name (06 §5). Below format 11 it
    /// must not: a reader that predates the key refuses the tree, and with it
    /// every file of the folder, as damage.
    /// </summary>
    public static bool HasAccountNames(ushort formatVersion) => formatVersion >= AccountNames;

    /// <summary>
    /// Whether a data container of this stamp seals its records' keys under
    /// its blob's agreements, each record's wrapping key derived with its
    /// object (05 §2.2), rather than under an agreement a record. Asked of a
    /// container's stamp and not a repository's version: a repository
    /// upgraded to format 12 still holds stamp-9 data blobs, whose shares
    /// each took an agreement of their own.
    /// </summary>
    public static bool HasBlobSealingAgreements(ushort containerVersion) => containerVersion >= BlobSealingAgreements;

    /// <summary>
    /// The version a blob of this class is stamped with inside a repository
    /// of <paramref name="repositoryFormatVersion"/> — which is not the same
    /// number, and the one place that says so.
    /// </summary>
    /// <remarks>
    /// A format-2 repository writes <see cref="Symmetric"/> metadata blobs
    /// and <see cref="SealedDataPlane"/> data blobs, because the symmetric
    /// construction is the one format 1 defined and format 2 kept byte for
    /// byte (ADR-0014 Amendment 1); a format-3 repository writes
    /// <see cref="RelocatableRecords"/> for both, and so do format-4 and
    /// format-5 ones, whose changes are to the index alone, format-6
    /// ones, whose changes are to what a manifest may say, format-7 ones,
    /// whose change is to what a failure may say, and format-8 ones, whose
    /// change is an object. A format-9 repository writes
    /// <see cref="UnstatedRecordLengths"/>, because its change is to the
    /// record's header, which a reader must know to parse before it holds
    /// any key, and so do format-10 ones, whose change is to what a writer
    /// puts in a record, and format-11 ones, whose change is to what a tree
    /// may say. A format-12 repository stamps its data blobs
    /// <see cref="BlobSealingAgreements"/>, because a reader must know which
    /// derivation a record's share takes, and its metadata blobs
    /// <see cref="UnstatedRecordLengths"/>, because their records carry no
    /// share and are format 9's byte for byte. The stamp is AAD input, so
    /// answering this wrongly does not produce a warning — it produces a blob
    /// whose own repository cannot open it.
    /// </remarks>
    /// <param name="repositoryFormatVersion">The descriptor's format version.</param>
    /// <param name="dataClass">Whether the blob is a data blob.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The repository is at a version this implementation does not write, whose containers it cannot name.
    /// </exception>
    public static ushort ContainerVersion(ushort repositoryFormatVersion, bool dataClass)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(repositoryFormatVersion, FormatLimits.LatestFormatVersion);

        if (dataClass && HasBlobSealingAgreements(repositoryFormatVersion))
        {
            return BlobSealingAgreements;
        }

        if (HasUnstatedRecordLengths(repositoryFormatVersion))
        {
            return UnstatedRecordLengths;
        }

        if (HasRelocatableRecords(repositoryFormatVersion))
        {
            return RelocatableRecords;
        }

        return dataClass ? SealedDataPlane : Symmetric;
    }
}
