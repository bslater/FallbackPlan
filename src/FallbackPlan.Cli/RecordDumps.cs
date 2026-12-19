using System.Globalization;
using FallbackPlan.Domain;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Packing;

namespace FallbackPlan.Cli;

/// <summary>
/// What the engineering verbs print of a repository's records: the objects
/// <c>archive</c> published, a blob's envelope and record table, and a
/// manifest's decoded fields. Each line names a field as the specification
/// names it, to be read beside the specification, so it is a diagnostic
/// record, which ADR-0031 leaves aside as it does findings and logs
/// (Amendment 82).
/// </summary>
internal static class RecordDumps
{
    /// <summary>Writes the objects one <c>archive</c> published.</summary>
    /// <param name="output">Where the lines go.</param>
    /// <param name="snapshotId">The snapshot's identity.</param>
    /// <param name="published">What the publication wrote.</param>
    public static void WriteArchived(TextWriter output, byte[] snapshotId, PublishedSnapshot published)
    {
        output.WriteLine($"snapshot id       {Convert.ToHexString(snapshotId).ToLowerInvariant()}");
        output.WriteLine($"snapshot object   {Hex(published.SnapshotObjectId.ToArray())}");
        output.WriteLine($"file version      {Hex(published.FileVersionObjectId.ToArray())}");
        output.WriteLine($"root tree         {Hex(published.RootTreeObjectId.ToArray())}");
        foreach (var deltaId in published.DeltaIds)
        {
            output.WriteLine($"index delta       {deltaId.ToBase32()}");
        }

        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"segments          {published.Archive.SegmentReferences.Count} ({published.Archive.LogicalLength} bytes) in {published.Archive.Blobs.Count} data blob(s)"));
    }

    /// <summary>Writes one blob's envelope and record table.</summary>
    /// <param name="output">Where the lines go.</param>
    /// <param name="reader">The blob, opened.</param>
    /// <param name="metadataLength">The length the store holds of it.</param>
    public static void WriteBlob(TextWriter output, BlobReader reader, long metadataLength)
    {
        var envelope = reader.Envelope;
        output.WriteLine($"blob id        {Convert.ToHexString(envelope.BlobId.ToArray()).ToLowerInvariant()}");
        output.WriteLine($"class          {envelope.BlobClass}");
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"key generation {envelope.KeyGeneration.Value}"));
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"counter        {envelope.BlobCounter}"));
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"records        {reader.RecordTable.Count} in {metadataLength} bytes"));

        foreach (var entry in reader.RecordTable)
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  [{entry.Ordinal}] {entry.ObjectType,-18} offset {entry.PhysicalOffset,10} stored {entry.StoredLength,9} logical {entry.LogicalLength,10}  {Hex(entry.ObjectId.ToArray())}"));
        }
    }

    /// <summary>Writes one manifest record's decoded fields, or its length where it is no manifest.</summary>
    /// <param name="output">Where the lines go.</param>
    /// <param name="entry">The record's entry in its blob's table.</param>
    /// <param name="read">The record, read.</param>
    public static void WriteManifest(TextWriter output, RecordTableEntry entry, RecordReadResult read)
    {
        output.WriteLine($"object type    {entry.ObjectType}");
        switch (entry.ObjectType)
        {
            case ObjectType.FileVersionManifest:
                var fileVersion = FileVersionManifestCodec.Decode(read.Plaintext!);
                output.WriteLine($"name           {System.Text.Encoding.UTF8.GetString(fileVersion.Name.Span)}");
                output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"length         {fileVersion.LogicalLength}"));
                // A large file's references and holes are in the runs
                // its manifest lists, not in the manifest (ADR-0202).
                if (fileVersion.ReferenceRuns.Count > 0)
                {
                    output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"reference runs {fileVersion.ReferenceRuns.Count}"));
                    foreach (var listed in fileVersion.ReferenceRuns)
                    {
                        output.WriteLine($"run            {listed}");
                    }
                }
                else
                {
                    output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"segments       {fileVersion.SegmentReferences.Count} (+{fileVersion.SparseExtents.Count} sparse extents)"));
                }

                output.WriteLine($"whole-file     sha256:{Hex(fileVersion.WholeFileHash)}");
                foreach (var diagnostic in fileVersion.CaptureDiagnostics)
                {
                    output.WriteLine($"diagnostic     {diagnostic}");
                }

                WriteFileFlags(output, fileVersion.Metadata.FileFlags);
                if (fileVersion.LinkForm == LinkForm.MountPoint)
                {
                    output.WriteLine("link form      mount point");
                }

                break;

            case ObjectType.TreeManifest:
                var tree = TreeManifestCodec.Decode(read.Plaintext!);
                WriteFileFlags(output, tree.Metadata?.FileFlags ?? FileFlagBits.None);
                output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"entries        {tree.Entries.Count}"));
                foreach (var treeEntry in tree.Entries)
                {
                    output.WriteLine(
                        $"  {treeEntry.EntryKind,-10} {System.Text.Encoding.UTF8.GetString(treeEntry.Name.Span)}  {Hex(treeEntry.ObjectId.ToArray())}");
                }

                break;

            case ObjectType.SnapshotManifest:
                var snapshot = SnapshotManifestCodec.Decode(read.Plaintext!);
                output.WriteLine($"snapshot id    {Hex(snapshot.Manifest.SnapshotId)}");
                output.WriteLine($"root tree      {Hex(snapshot.Manifest.RootTree.ToArray())}");
                output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"generation     {snapshot.Manifest.PublicationGeneration}"));
                output.WriteLine($"client         {snapshot.Manifest.ClientVersion}");
                output.WriteLine($"consistency    {CliApplication.ConsistencyName(snapshot.Manifest.ConsistencyMethod)}");
                break;

            case ObjectType.PolicyManifest:
                var policy = PolicyManifestCodec.Decode(read.Plaintext!);
                output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"segmentation   0x{policy.SegmentationProfile:x4} (size/target {policy.SegmentSizeOrTarget})"));
                output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"blob targets   {policy.BlobTargetSize}/{policy.BlobMaxSize} (max {policy.BlobMaxRecordCount} records)"));
                break;

            case ObjectType.ReferenceRun:
                var run = ReferenceRunCodec.Decode(read.Plaintext!);
                output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"stretch        {run.Start} to {run.Start + run.Length}"));
                output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"segments       {run.SegmentReferences.Count} (+{run.SparseExtents.Count} sparse extents)"));
                break;

            case ObjectType.ErrorManifest:
                var errors = ErrorManifestCodec.Decode(read.Plaintext!);
                output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"failures       {errors.Failures.Count}"));
                break;

            default:
                output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"length         {read.Plaintext!.Length} bytes (not a manifest type — no decoder applied)"));
                break;
        }
    }

    /// <summary>
    /// The flags a manifest's metadata key 11 keeps, a file's or a folder's,
    /// on a line of their own (ADR-0180 Amendment 3). One that names them in
    /// a diagnostic shows them there.
    /// </summary>
    private static void WriteFileFlags(TextWriter output, FileFlagBits flags)
    {
        if (flags != FileFlagBits.None)
        {
            output.WriteLine($"file flags     {string.Join(", ", MetadataRules.FileFlagNamesOf(flags))}");
        }
    }

    private static string Hex(ReadOnlyMemory<byte> bytes) => Convert.ToHexString(bytes.Span).ToLowerInvariant();
}
