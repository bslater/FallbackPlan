namespace FallbackPlan.Domain;

/// <summary>
/// The repository format's hard limits (specification 00 §8). A limit is
/// enforced <em>before</em> allocating, and an object that exceeds one is a
/// damage finding, not merely a rejected input — a conforming writer cannot
/// have produced it.
/// </summary>
public static class FormatLimits
{
    /// <summary>
    /// The repository format version a new repository is created with unless
    /// told otherwise, and the one the service's upgrade verb moves a set to:
    /// format 12, which seals a data blob's record keys under one key
    /// agreement, each record's wrapping key derived with its object
    /// ([ADR-0235](../../docs/adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md)),
    /// whose folders name the accounts and groups their entries' access lists
    /// name by number (format 11), whose records' stored lengths are padded to
    /// a Padmé length (format 10), whose records' headers state no plaintext
    /// length (format 9), whose large files' references may be written in
    /// reference runs (format 8), whose capture failures are format 7's, whose
    /// manifests are otherwise format 6's and whose index is format 5's. The
    /// descriptor carries it.
    /// </summary>
    /// <remarks>
    /// It equals <see cref="LatestFormatVersion"/>, and that is the rule
    /// rather than a coincidence: a product that can read a format creates at
    /// it, or the format reaches nobody. The two constants stay separate
    /// because they answer different questions — what a reader accepts, and
    /// what a writer makes — and a build that ever needs them to differ is
    /// taking a decision, not inheriting one, as the builds that brought the
    /// wire of formats 9, 10, 11 and 12 before their defaults did (ADR-0223
    /// §7, ADR-0224 §6, ADR-0234's and ADR-0235's Building it). An existing
    /// repository is not migrated by this: its version is fixed at creation
    /// and moves only under a signed upgrade record.
    /// </remarks>
    public const ushort FormatVersion = FormatVersions.BlobSealingAgreements;

    /// <summary>
    /// The newest repository format this implementation reads: format 12.
    /// Readers accept every version from <see cref="FormatVersions.SealedDataPlane"/>
    /// to this one (<see cref="FormatVersions.IsReadable"/>), so a format-2
    /// repository written before the default moved is read in place and never
    /// rewritten. Format 1 was withdrawn before any freeze; the numbers are
    /// not renumbered, because they are bound into every descriptor and every
    /// sealed blob's AAD already on disk.
    /// </summary>
    public const ushort LatestFormatVersion = FormatVersions.BlobSealingAgreements;

    /// <summary>
    /// The version stamped on a <b>symmetric</b> container — a metadata blob
    /// or a standalone record — inside a format-2 repository. The symmetric
    /// construction is the one format 1 defined and format 2 kept byte for
    /// byte (specification 03 §9), and the stamp is AAD, so this is a fact
    /// about bytes on disk rather than a choice: a reader deriving the wrong
    /// value opens nothing.
    /// </summary>
    public const ushort SymmetricFormatVersion = 1;

    /// <summary>Maximum stored (ciphertext) length of one record: 64 MiB.</summary>
    public const int MaxRecordStoredLength = 64 * 1024 * 1024;

    /// <summary>Maximum number of records in one blob: 65 536.</summary>
    public const int MaxRecordsPerBlob = 65_536;

    /// <summary>Maximum size of one blob: 512 MiB.</summary>
    public const long MaxBlobSize = 512L * 1024 * 1024;

    /// <summary>Maximum size of one metadata object: 16 MiB.</summary>
    public const int MaxMetadataObjectSize = 16 * 1024 * 1024;

    /// <summary>Maximum CBOR body length of the repository descriptor: 65 536 bytes.</summary>
    public const int MaxDescriptorCborLength = 65_536;

    /// <summary>Maximum segment references in one file-version manifest: 1 048 576.</summary>
    public const int MaxSegmentReferencesPerManifest = 1_048_576;

    /// <summary>Maximum length of one path component: 1 024 bytes.</summary>
    public const int MaxPathComponentLength = 1_024;

    /// <summary>Maximum path depth: 512 components.</summary>
    public const int MaxPathDepth = 512;

    /// <summary>Maximum length of one name a tree's key 6 gives an account: 512 UTF-8 bytes (06 §5.1).</summary>
    public const int MaxAccountNameBytes = 512;
}
