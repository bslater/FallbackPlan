using System.Buffers.Binary;
using System.Globalization;
using Bodu;
using FallbackPlan.Domain;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Storage.Abstractions;

namespace FallbackPlan.Retention;

/// <summary>
/// Collects a per-file source-identity hint once its snapshot is gone and no
/// snapshot still listed would be answered by it (FR-GC-017, specification 06
/// §11.4, ADR-0090 Amendment 2).
/// </summary>
/// <remarks>
/// <para>
/// A reader asks the hints under one source key for the newest at or before
/// the capture time of a listed snapshot, the one a catalogue rebuild opened
/// from. A hint captured at <c>t</c> is therefore the answer for a snapshot
/// captured from <c>t</c> up to, and not including, the next later capture
/// time among the hints for the same file. It is needed while a listed
/// snapshot falls there. The source key, the capture time and the snapshot
/// are all in the key, so a hint is judged without being read.
/// </para>
/// <para>
/// The hints are listed before the journal is read, and none is judged beside
/// a backup, for the reason <see cref="IdentityPackCollector"/> gives: an
/// installation from before the packs that still publishes writes its hints
/// before its snapshot. A hint written after the listing is not judged.
/// </para>
/// </remarks>
internal static class IdentityHintCollector
{
    private const int Base32IdLength = 26;

    private const int IdLength = 16;

    /// <summary>One listed hint, as its key names it, in the space of 40 bytes.</summary>
    /// <param name="SourceKey">The source key, read big-endian.</param>
    /// <param name="CapturedAt">Its snapshot's capture time, epoch milliseconds.</param>
    /// <param name="SnapshotId">The snapshot that published it, read big-endian.</param>
    internal readonly record struct ListedHint(UInt128 SourceKey, ulong CapturedAt, UInt128 SnapshotId);

    /// <summary>
    /// Lists the hints a pass may judge, before it reads the journal. A key
    /// not shaped exactly as a hint's is left out, and so never deleted.
    /// </summary>
    /// <param name="store">The store the pass collects at.</param>
    /// <param name="cancellationToken">Cancels the listing.</param>
    /// <returns>The hints listed.</returns>
    public static async ValueTask<IReadOnlyList<ListedHint>> ListAsync(
        IObjectStore store, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(store);

        var hints = new List<ListedHint>();
        await foreach (var entry in store.ListAsync(
            MetadataStoreKeys.SourceIdentityHintsPrefix, ListOptions.Default, cancellationToken).ConfigureAwait(false))
        {
            if (Parse(entry.Key.Value) is { } hint)
            {
                hints.Add(hint);
            }
        }

        return hints;
    }

    /// <summary>
    /// Deletes each listed hint whose snapshot is not among
    /// <paramref name="listedSnapshots"/> and that no capture time in
    /// <paramref name="listedCapturedAt"/> would be answered by.
    /// </summary>
    /// <param name="store">The store the hints were listed at.</param>
    /// <param name="hints">The hints <see cref="ListAsync"/> listed before the journal was read.</param>
    /// <param name="listedSnapshots">The snapshots still listed, by their lowercase hexadecimal identifier.</param>
    /// <param name="listedCapturedAt">When each snapshot still listed was captured, epoch milliseconds.</param>
    /// <param name="cancellationToken">Cancels the pass.</param>
    /// <returns>How many hints were deleted.</returns>
    public static async ValueTask<int> CollectAsync(
        IObjectStore store,
        IReadOnlyList<ListedHint> hints,
        IReadOnlySet<string> listedSnapshots,
        IReadOnlyCollection<ulong> listedCapturedAt,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(store);
        ThrowHelper.ThrowIfNull(hints);
        ThrowHelper.ThrowIfNull(listedSnapshots);
        ThrowHelper.ThrowIfNull(listedCapturedAt);

        var times = listedCapturedAt.ToArray();
        Array.Sort(times);

        var ordered = new List<ListedHint>(hints);
        ordered.Sort(static (left, right) => left.SourceKey != right.SourceKey
            ? left.SourceKey.CompareTo(right.SourceKey)
            : left.CapturedAt.CompareTo(right.CapturedAt));

        var collected = 0;
        for (var index = 0; index < ordered.Count; index++)
        {
            var hint = ordered[index];
            if (listedSnapshots.Contains(Hex(hint.SnapshotId))
                || Answers(times, hint.CapturedAt, NextCapturedAt(ordered, index)))
            {
                continue;
            }

            DeleteResult deleted;
            try
            {
                deleted = await store.DeleteAsync(KeyOf(hint), DeleteConditions.None, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Any fault type, as the sweep's: a hint left answers for a
                // snapshot no longer listed, and the next pass tries it again.
                continue;
            }

            collected += deleted.Outcome == DeleteOutcome.Deleted ? 1 : 0;
        }

        return collected;
    }

    /// <summary>
    /// The next later capture time among the hints for the same source key,
    /// or null when this is the latest. Hints captured at the same moment
    /// share their window, so which of them a reader takes does not matter.
    /// </summary>
    private static ulong? NextCapturedAt(List<ListedHint> ordered, int index)
    {
        var hint = ordered[index];
        for (var later = index + 1; later < ordered.Count && ordered[later].SourceKey == hint.SourceKey; later++)
        {
            if (ordered[later].CapturedAt > hint.CapturedAt)
            {
                return ordered[later].CapturedAt;
            }
        }

        return null;
    }

    /// <summary>Whether a listed snapshot was captured at or after <paramref name="from"/> and before <paramref name="until"/>.</summary>
    private static bool Answers(ulong[] times, ulong from, ulong? until)
    {
        var first = Array.BinarySearch(times, from);
        if (first >= 0)
        {
            return true;
        }

        first = ~first;
        return first < times.Length && (until is not { } bound || times[first] < bound);
    }

    /// <summary>
    /// A hint's key read back, or null for a key not shaped exactly as
    /// <c>hints/identity/&lt;shard&gt;/&lt;source-key&gt;/&lt;captured-at&gt;/&lt;snapshot&gt;</c>
    /// renders: a hint is deleted only under the key it was listed under.
    /// </summary>
    private static ListedHint? Parse(string key)
    {
        var segments = key[MetadataStoreKeys.SourceIdentityHintsPrefix.Value.Length..].Split('/');
        if (segments.Length != 4
            || segments[1].Length != Base32IdLength
            || segments[2].Length != MetadataStoreKeys.Decimal16Length
            || segments[3].Length != Base32IdLength
            || !ulong.TryParse(segments[2], NumberStyles.None, CultureInfo.InvariantCulture, out var capturedAt))
        {
            return null;
        }

        Span<byte> sourceKey = stackalloc byte[IdLength];
        Span<byte> snapshot = stackalloc byte[IdLength];
        if (!Base32.TryDecode(segments[1], sourceKey, out var sourceKeyLength) || sourceKeyLength != IdLength
            || !Base32.TryDecode(segments[3], snapshot, out var snapshotLength) || snapshotLength != IdLength
            || !string.Equals(MetadataStoreKeys.SourceIdentityHint(sourceKey, capturedAt, snapshot).Value, key, StringComparison.Ordinal))
        {
            return null;
        }

        return new ListedHint(
            BinaryPrimitives.ReadUInt128BigEndian(sourceKey), capturedAt, BinaryPrimitives.ReadUInt128BigEndian(snapshot));
    }

    private static ObjectKey KeyOf(ListedHint hint)
    {
        Span<byte> sourceKey = stackalloc byte[IdLength];
        Span<byte> snapshot = stackalloc byte[IdLength];
        BinaryPrimitives.WriteUInt128BigEndian(sourceKey, hint.SourceKey);
        BinaryPrimitives.WriteUInt128BigEndian(snapshot, hint.SnapshotId);
        return MetadataStoreKeys.SourceIdentityHint(sourceKey, hint.CapturedAt, snapshot);
    }

    private static string Hex(UInt128 snapshotId)
    {
        Span<byte> snapshot = stackalloc byte[IdLength];
        BinaryPrimitives.WriteUInt128BigEndian(snapshot, snapshotId);
        return Convert.ToHexStringLower(snapshot);
    }
}
