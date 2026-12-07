using Bodu;
using System.Security.Cryptography;
using FallbackPlan.Domain;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Packing;

namespace FallbackPlan.Repository;

/// <summary>
/// Restores a file version from its manifest (specification 06 §4, 04 §6–§7;
/// FR-RST-002, FR-RST-005): coverage validated by the codec, every segment
/// through the full 04 §6 sequence, and the whole-file hash verified over the
/// reassembly <b>before</b> a single byte reaches the caller's destination —
/// per-segment verification proves each part; the whole-file hash proves the
/// assembly.
/// </summary>
/// <remarks>
/// A sparse extent is hashed as the zeroes it reads as and never written
/// (09 §4; FR-ARCH-013). The spool keeps it as a hole, and so does a
/// destination with nothing past where the file begins, because every
/// platform reads zeroes from a range a write skipped. A destination that
/// cannot seek, or already holds bytes where the file will go, is given the
/// zeroes written out instead.
/// </remarks>
public sealed class RestoreEngine
{
    private static readonly byte[] Zeroes = new byte[64 * 1024];

    private readonly RepositoryReader _reader;
    private readonly string _spoolDirectory;

    /// <summary>Creates an engine over a loaded reader.</summary>
    /// <param name="reader">The reader segments come from.</param>
    /// <param name="spoolDirectory">
    /// Where a file's reassembly waits for its whole-file hash to verify; the
    /// system temporary directory by default.
    /// </param>
    public RestoreEngine(RepositoryReader reader, string? spoolDirectory = null)
    {
        ThrowHelper.ThrowIfNull(reader);
        _reader = reader;
        _spoolDirectory = spoolDirectory ?? Path.GetTempPath();
    }

    /// <summary>
    /// Restores <paramref name="manifest"/> into
    /// <paramref name="destination"/>, from its current position. Nothing is
    /// written unless everything — every segment and the final hash —
    /// verifies (FR-RST-005).
    /// </summary>
    public ValueTask<RestoreResult> RestoreFileAsync(
        FileVersionManifest manifest,
        Stream destination,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(destination);
        return RestoreAsync(manifest, destination, part: null, takeUp: false, cancellationToken);
    }

    /// <summary>
    /// Restores <paramref name="manifest"/> as a file made new at
    /// <paramref name="path"/>, and leaves it there once everything — every
    /// segment and the final hash — verifies (FR-RST-005). One that does not
    /// is removed. For a caller that writes its file beside where it lands
    /// and moves it there itself, so the file is written once, holes and all,
    /// and needs no room anywhere else (ADR-0173 Amendment 3).
    /// </summary>
    /// <remarks>
    /// Made new, so a name already taken, a link included, is refused rather
    /// than written through: the caller removes what stands there first.
    /// </remarks>
    /// <param name="manifest">The file version.</param>
    /// <param name="path">Where the file is assembled, and stays.</param>
    /// <param name="cancellationToken">Cancels the restore; what was assembled is removed.</param>
    public ValueTask<RestoreResult> AssembleFileAsync(
        FileVersionManifest manifest,
        string path,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNullOrWhiteSpace(path);
        return RestoreAsync(manifest, destination: null, path, takeUp: false, cancellationToken);
    }

    /// <summary>
    /// Restores <paramref name="manifest"/> as the overload without a part
    /// does, assembling it in <paramref name="part"/> (ADR-0129). The part is
    /// kept unless the file is emitted or its assembly is refused, so a run
    /// stopped in the file, or one a segment would not read for, leaves what
    /// it had assembled.
    /// </summary>
    /// <param name="manifest">The file version.</param>
    /// <param name="destination">Where the verified file is emitted.</param>
    /// <param name="part">Where the file is assembled, and kept.</param>
    /// <param name="takeUp">
    /// Whether a part already there is this run's to take up: it is, piece by
    /// piece, so far as each segment of it proves and each hole reads as
    /// zeroes, and only the rest is read from the store. Otherwise a part
    /// already there is assembled over.
    /// </param>
    /// <param name="cancellationToken">Cancels the restore, leaving the part.</param>
    public ValueTask<RestoreResult> RestoreFileAsync(
        FileVersionManifest manifest,
        Stream destination,
        string part,
        bool takeUp,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(destination);
        ThrowHelper.ThrowIfNullOrWhiteSpace(part);
        return RestoreAsync(manifest, destination, part, takeUp, cancellationToken);
    }

    /// <summary>
    /// Assembles <paramref name="manifest"/> in <paramref name="part"/>, or in
    /// a spool of the engine's own, and emits it into
    /// <paramref name="destination"/> once it verifies. With no destination,
    /// the part is the file, and stays only once it verifies.
    /// </summary>
    private async ValueTask<RestoreResult> RestoreAsync(
        FileVersionManifest manifest,
        Stream? destination,
        string? part,
        bool takeUp,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(manifest);

        var spoolPath = part ?? Path.Combine(_spoolDirectory, $"fbp-restore-{Guid.NewGuid():n}.spool");
        // A large file's holes are in its runs, which are read only as it
        // is assembled (ADR-0202), so its spool may hold them from the start.
        var holes = manifest.SparseExtents.Count > 0 || manifest.ReferenceRuns.Count > 0;
        var keep = part is not null && destination is not null;

        // Only what this call made is removed: a name it could not make new
        // is someone else's.
        var made = false;

        try
        {
            using var wholeFile = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            var spool = SparseFile.Create(
                spoolPath,
                part is null || destination is null ? FileMode.CreateNew : takeUp ? FileMode.OpenOrCreate : FileMode.Create,
                holes);
            made = true;
            await using (spool.ConfigureAwait(false))
            {
                // Where the file holds data, adjacent segments as one range,
                // for an emission that leaves its holes as holes.
                var data = new List<(long Offset, long Length)>();
                long? resumed = takeUp ? null : 0;
                try
                {
                    // A large file is assembled a reference run at a time
                    // (ADR-0202), so what this holds of its pieces is one run's.
                    await foreach (var pieces in RestorePart.StretchesAsync(manifest, _reader, cancellationToken).ConfigureAwait(false))
                    {
                        AddData(data, pieces);
                        var taken = 0;
                        if (resumed is null)
                        {
                            taken = await TakeUpAsync(spool, pieces, wholeFile, cancellationToken).ConfigureAwait(false);
                            if (taken < pieces.Count)
                            {
                                resumed = spool.Position;
                            }
                        }

                        // Every segment this stretch still needs, fetched in as
                        // few reads as the reader's bounds allow before the loop
                        // asks for the first of them (NFR-PERF-009). What the
                        // reader then holds is bounded by its own budget, not by
                        // this file.
                        _ = await _reader.PrefetchAsync(
                            [.. pieces.Skip(taken).Where(piece => piece.Item2 is not null).Select(piece => piece.Item2!.Value.ObjectId)],
                            cancellationToken).ConfigureAwait(false);

                        foreach (var (_, reference, extent) in pieces.Skip(taken))
                        {
                            if (reference is { } segment)
                            {
                                var read = await _reader.ReadSegmentAsync(segment.ObjectId, cancellationToken).ConfigureAwait(false);

                                if (read.Outcome != RecordReadOutcome.Ok)
                                {
                                    return Refuse($"Segment at offset {segment.LogicalOffset}: {read.Outcome} — {read.Detail}");
                                }

                                if (read.Plaintext!.LongLength != segment.LogicalLength)
                                {
                                    return Refuse(
                                        $"Segment at offset {segment.LogicalOffset} restored {read.Plaintext.Length} bytes; the reference declares {segment.LogicalLength}.");
                                }

                                // In the call: the spool's handle is synchronous and
                                // it holds no buffer, so an asynchronous write would
                                // only hand the same call to another thread.
                                spool.Write(read.Plaintext);
                                wholeFile.AppendData(read.Plaintext);
                            }
                            else if (extent is { } sparse)
                            {
                                // The hash covers the zeroes a hole reads as (06
                                // §4.2), so a filesystem without sparse support
                                // still verifies. The spool skips it.
                                AppendZeroes(wholeFile, sparse.Length);
                                spool.Seek((long)sparse.Length, SeekOrigin.Current);
                            }
                        }
                    }
                }
                catch (ManifestValidationException damaged)
                {
                    // A run that did not read, or does not follow the one
                    // before it: the file cannot be read whole, and is never
                    // put down short.
                    return Refuse(damaged.Message);
                }

                resumed ??= spool.Position;

                // A file ending in a hole has nothing written past its last
                // data, so its length is set rather than reached: to where the
                // last piece ends, which is where the hash stopped.
                spool.SetLength(spool.Position);

                var hash = new byte[32];
                wholeFile.GetHashAndReset(hash);

                // 06 §4.2: verified AFTER reassembly and BEFORE emission —
                // the assembly check per-segment verification cannot make.
                if (!hash.AsSpan().SequenceEqual(manifest.WholeFileHash.Span))
                {
                    keep = false;
                    return Refuse(
                        "Every segment verified individually, but the reassembly does not hash to whole_file_hash (specification 06 §4.2; FR-RST-002).");
                }

                if (destination is null)
                {
                    keep = true;
                    return new RestoreResult(true, spool.Length, hash, null) { Resumed = resumed.Value };
                }

                if (holes && destination.CanSeek && destination.Position >= destination.Length)
                {
                    await EmitLeavingHolesAsync(spool, destination, data, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    spool.Position = 0;
                    await spool.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
                }

                keep = false;
                return new RestoreResult(true, spool.Length, hash, null) { Resumed = resumed.Value };
            }
        }
        finally
        {
            if (!keep && made && File.Exists(spoolPath))
            {
                File.Delete(spoolPath);
            }
        }

        static RestoreResult Refuse(string detail) => new(false, 0, null, detail);
    }

    /// <summary>
    /// Takes up what a kept part already holds of one stretch of the file, in
    /// the file's order and by <see cref="RestorePart"/>'s rule, from where
    /// the stretch before it was taken to, hashing what is taken as the rest
    /// will be. Where it stops short of the stretch's end, the part is cut back
    /// to the end of what it took: nothing after that is taken up.
    /// </summary>
    /// <returns>How many of <paramref name="pieces"/> were taken.</returns>
    private async ValueTask<int> TakeUpAsync(
        FileStream part,
        List<(ulong Offset, SegmentReference? Reference, SparseExtent? Extent)> pieces,
        IncrementalHash wholeFile,
        CancellationToken cancellationToken)
    {
        var start = part.Position;
        var (taken, end) = await RestorePart.WalkAsync(
            part,
            pieces,
            (reference, plaintext) => _reader.Proves(reference, plaintext),
            (plaintext, length) =>
            {
                if (plaintext is null)
                {
                    AppendZeroes(wholeFile, (ulong)length);
                }
                else
                {
                    wholeFile.AppendData(plaintext);
                }
            },
            cancellationToken).ConfigureAwait(false);

        var reached = taken == 0 ? start : end;
        part.Position = reached;
        if (taken < pieces.Count)
        {
            part.SetLength(reached);
        }

        return taken;
    }

    /// <summary>Adds <paramref name="pieces"/>' segments to where the file holds data, joining each to the range it continues.</summary>
    private static void AddData(
        List<(long Offset, long Length)> data,
        List<(ulong Offset, SegmentReference? Reference, SparseExtent? Extent)> pieces)
    {
        foreach (var (_, reference, _) in pieces)
        {
            if (reference is not { } segment)
            {
                continue;
            }

            if (data.Count > 0 && data[^1].Offset + data[^1].Length == segment.LogicalOffset)
            {
                data[^1] = (data[^1].Offset, data[^1].Length + segment.LogicalLength);
            }
            else
            {
                data.Add((segment.LogicalOffset, segment.LogicalLength));
            }
        }
    }

    /// <summary>
    /// Copies only the spool's data into <paramref name="destination"/>, each
    /// range where the spool holds it, counted from where the destination
    /// stands, and sets the length — so a hole is never written there either.
    /// The destination is left at the file's end, where a dense copy leaves
    /// it. The ranges are where the spool's segments were written, so what
    /// lands is what was hashed. Called only for a destination with nothing
    /// past its position, where a skipped range reads as zeroes on every
    /// platform.
    /// </summary>
    private static async ValueTask EmitLeavingHolesAsync(
        FileStream spool,
        Stream destination,
        List<(long Offset, long Length)> data,
        CancellationToken cancellationToken)
    {
        if (destination is FileStream file)
        {
            _ = SparseFile.AllowHoles(file.SafeFileHandle);
        }

        var start = destination.Position;
        var buffer = new byte[64 * 1024];

        foreach (var (offset, length) in data)
        {
            spool.Position = offset;
            destination.Position = start + offset;

            var remaining = length;
            while (remaining > 0)
            {
                var take = (int)Math.Min(remaining, (long)buffer.Length);
                await spool.ReadExactlyAsync(buffer.AsMemory(0, take), cancellationToken).ConfigureAwait(false);
                await destination.WriteAsync(buffer.AsMemory(0, take), cancellationToken).ConfigureAwait(false);
                remaining -= take;
            }
        }

        destination.SetLength(start + spool.Length);
        destination.Position = start + spool.Length;
    }

    private static void AppendZeroes(IncrementalHash hash, ulong length)
    {
        while (length > 0)
        {
            var take = (int)Math.Min(length, (ulong)Zeroes.Length);
            hash.AppendData(Zeroes.AsSpan(0, take));
            length -= (ulong)take;
        }
    }
}
