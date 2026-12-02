using FallbackPlan.Domain.Identifiers;

namespace FallbackPlan.Repository.Catalogue.Forensic;

/// <summary>
/// A file version's row, as a forensic walk keeps it in its scan until the
/// rebuild writes what it kept into the catalogue (ADR-0218).
/// </summary>
/// <param name="ObjectId">The version's object identifier.</param>
/// <param name="LogicalLength">The file's length.</param>
/// <param name="ModifiedAt">When the file was last modified, if its manifest says.</param>
/// <param name="HasAlternateStreams">Whether the version carries alternate streams.</param>
/// <param name="MetadataDigest">The digest of what the manifest states of the file besides its content.</param>
internal readonly record struct StagedVersion(
    ObjectId ObjectId, ulong LogicalLength, ulong? ModifiedAt, bool HasAlternateStreams, byte[]? MetadataDigest);

/// <summary>
/// What a forensic walk recorded a file version as needing at one time, a
/// manifest's contents or a run's, as it keeps them in its scan until the
/// rebuild writes what it kept into the catalogue (ADR-0218).
/// </summary>
/// <param name="VersionId">The version's object identifier.</param>
/// <param name="Contents">What it needs, in the order its manifest or run names them.</param>
internal readonly record struct StagedContents(ObjectId VersionId, IReadOnlyList<ObjectId> Contents);
