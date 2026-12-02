using FallbackPlan.Domain.Identifiers;

namespace FallbackPlan.Repository.Catalogue.Forensic;

/// <summary>
/// One footer's row of the catalogue's delta ledger, as a forensic scan
/// keeps it until it writes what the footers located (ADR-0216): numbered in
/// the order the footers were read, with the blob its locations name if it
/// names any.
/// </summary>
/// <param name="Number">The scan's number for it, in the order its footer was read.</param>
/// <param name="DeltaId">The ledger's identity for it, derived from its blob.</param>
/// <param name="WriterId">The writer the blob's envelope names.</param>
/// <param name="Sequence">The blob's counter, which the ledger holds as the delta's sequence.</param>
/// <param name="Generation">The blob's key generation.</param>
/// <param name="Blob">The blob its locations name, or null where its footer holds no record.</param>
internal readonly record struct StagedDelta(
    long Number, DeltaId DeltaId, WriterId WriterId, ulong Sequence, ulong Generation, BlobId? Blob);

/// <summary>
/// The numbers the catalogue gave a staged delta's blob and writer, for a
/// delta the ledger holds and whose footer holds records.
/// </summary>
/// <param name="Number">The scan's number for the delta.</param>
/// <param name="BlobRef">The catalogue's number for the blob.</param>
/// <param name="WriterRef">The catalogue's number for the writer.</param>
internal readonly record struct WrittenDelta(long Number, long BlobRef, long WriterRef);
