using FallbackPlan.Domain.Identifiers;

namespace FallbackPlan.Repository.Catalogue.Forensic;

/// <summary>
/// What a forensic walk recorded a file version as needing at one time, a
/// manifest's contents or a run's, as it keeps them in its scan until the
/// rebuild writes what it kept into the catalogue (ADR-0218).
/// </summary>
/// <param name="VersionId">The version's object identifier.</param>
/// <param name="Contents">What it needs, in the order its manifest or run names them.</param>
internal readonly record struct StagedContents(ObjectId VersionId, IReadOnlyList<ObjectId> Contents);
