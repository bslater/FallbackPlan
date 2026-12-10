using System.Globalization;
using System.Security.Cryptography;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.SnapshotHelper.Resources;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FallbackPlan.SnapshotHelper;

/// <summary>
/// One way of taking a volume snapshot — VSS, APFS, Btrfs, ZFS, LVM — behind
/// the helper (ADR-0072 Amendment 3). The helper decides which is asked, from
/// its own probe of the path a caller names; a mechanism is never told
/// anything a caller said but the volume that probe found.
/// </summary>
internal interface IVolumeSnapshotMechanism
{
    /// <summary>
    /// The kind of volume snapshot it takes, as an offer names it: what the
    /// helper answers when it is asked to describe itself (ADR-0072
    /// Amendment 8). <see cref="Takes"/> still judges each offer of it.
    /// </summary>
    string Kind { get; }

    /// <summary>Whether this mechanism takes the volume snapshot an offer names.</summary>
    /// <param name="offer">The offer the helper's probe found; never <see cref="VolumeSnapshotOffer.None"/>.</param>
    /// <returns>Whether to ask it.</returns>
    bool Takes(VolumeSnapshotOffer offer);

    /// <summary>Takes a volume snapshot of a volume, under a name the helper gives it.</summary>
    /// <param name="volume">The volume, as the helper's probe described it.</param>
    /// <param name="name">The name: the helper's prefix, the time, and a random part.</param>
    /// <param name="cancellationToken">Cancels the taking.</param>
    /// <returns>Where the volume snapshot is read, and what it copies.</returns>
    ValueTask<TakenVolumeSnapshot> TakeAsync(VolumeDescription volume, string name, CancellationToken cancellationToken);

    /// <summary>Releases a volume snapshot by name.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="cancellationToken">Cancels the release.</param>
    /// <returns>A task completing once it is released.</returns>
    ValueTask ReleaseAsync(string name, CancellationToken cancellationToken);

    /// <summary>The name of every volume snapshot this mechanism finds on the machine, whoever took it.</summary>
    /// <param name="cancellationToken">Cancels the listing.</param>
    /// <returns>The names.</returns>
    ValueTask<IReadOnlyList<string>> NamesAsync(CancellationToken cancellationToken);
}

/// <summary>A volume snapshot a mechanism took.</summary>
/// <param name="Root">Where it can be read from.</param>
/// <param name="Base">The mount point or subvolume root it copies, which a read path is relative to.</param>
internal sealed record TakenVolumeSnapshot(string Root, string Base);

/// <summary>
/// What the helper holds, and the rules it holds it by (ADR-0072 Amendment 3):
/// at most <see cref="MostHeld"/> volume snapshots at once, each named with
/// <see cref="NamePrefix"/> and the time it was taken, and none for longer than
/// <see cref="LongestHeld"/>.
/// </summary>
/// <remarks>
/// A caller names a path and nothing else: the helper probes the path, and
/// the volume its own probe finds is the one a mechanism is asked for. A
/// caller releases only a name this helper took. Reaping works by name, so it
/// finds what a helper that stopped without releasing left behind, and never
/// touches a volume snapshot of another prefix.
/// </remarks>
/// <param name="mechanisms">The mechanisms, asked in order.</param>
/// <param name="describe">The probe.</param>
/// <param name="time">The clock a name's time is read from.</param>
/// <param name="logger">Where what it takes, releases, reaps and refuses is logged (ADR-0072 Amendment 5).</param>
internal sealed class SnapshotKeeper(
    IReadOnlyList<IVolumeSnapshotMechanism> mechanisms,
    Func<string, VolumeDescription> describe,
    TimeProvider time,
    ILogger? logger = null) : IDisposable
{
    /// <summary>What every volume snapshot the helper takes is named with first, and all it reaps.</summary>
    public const string NamePrefix = "fallbackplan-";

    /// <summary>
    /// The most volume snapshots the helper holds at once. A backup takes one
    /// for each volume among its roots, and a machine runs few backups at
    /// once; a caller asking for more is asking for something else.
    /// </summary>
    public const int MostHeld = 8;

    /// <summary>The time in a name, to the second, in UTC.</summary>
    private const string Stamp = "yyyyMMdd'T'HHmmss'Z'";

    /// <summary>How many characters <see cref="Stamp"/> writes.</summary>
    private const int StampLength = 16;

    /// <summary>Each kind of volume snapshot by the name a person knows its mechanism by.</summary>
    private static readonly Dictionary<string, string> KindNames = new(StringComparer.Ordinal)
    {
        ["vss"] = "VSS",
        ["apfs"] = "APFS",
        ["btrfs"] = "Btrfs",
        ["zfs"] = "ZFS",
        ["lvm"] = "LVM",
    };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, IVolumeSnapshotMechanism> _held = new(StringComparer.Ordinal);
    private readonly ILogger _log = logger ?? NullLogger.Instance;

    /// <summary>
    /// The longest the helper holds a volume snapshot before it reaps it. A
    /// publication releases its own as its capture walk drains; one held this
    /// long belongs to a caller that is gone.
    /// </summary>
    public static TimeSpan LongestHeld { get; } = TimeSpan.FromHours(24);

    /// <summary>Takes a volume snapshot of the volume holding a path.</summary>
    /// <param name="path">The path a caller named.</param>
    /// <param name="cancellationToken">Cancels the taking.</param>
    /// <returns><see cref="HelperMessage.Taken"/>, or <see cref="HelperMessage.Refused"/> saying why not.</returns>
    public async Task<HelperMessage> TakeAsync(string path, CancellationToken cancellationToken)
    {
        var answer = await AnswerTakeAsync(path, cancellationToken).ConfigureAwait(false);
        if (answer is HelperMessage.Taken taken)
        {
            Log.Taken(_log, taken.Name, path, taken.Root);
        }
        else if (answer is HelperMessage.Refused refused)
        {
            Log.TakeRefused(_log, path, refused.Reason);
        }

        return answer;
    }

    /// <summary>
    /// Says whether a mechanism of this helper takes volume snapshots of a
    /// kind (ADR-0072 Amendment 8). It probes nothing and takes nothing, so
    /// it waits for no take being made, and it logs nothing: it is asked as
    /// a person types a draft.
    /// </summary>
    /// <param name="kind">The kind, as an offer names it.</param>
    /// <returns><see cref="HelperMessage.Takes"/>, or <see cref="HelperMessage.Refused"/> saying that none does.</returns>
    public HelperMessage Describe(string kind) =>
        mechanisms.Any(mechanism => string.Equals(mechanism.Kind, kind, StringComparison.Ordinal))
            ? new HelperMessage.Takes(kind)
            : new HelperMessage.Refused(Strings.FormatSnapshotKeeper_TakesNone(KindNames.GetValueOrDefault(kind, kind)));

    /// <summary>Releases a volume snapshot this helper took.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="cancellationToken">Cancels the release.</param>
    /// <returns><see cref="HelperMessage.Released"/>, or <see cref="HelperMessage.Refused"/> saying why not.</returns>
    public async Task<HelperMessage> ReleaseAsync(string name, CancellationToken cancellationToken)
    {
        var answer = await AnswerReleaseAsync(name, cancellationToken).ConfigureAwait(false);
        if (answer is HelperMessage.Released)
        {
            Log.Released(_log, name);
        }
        else if (answer is HelperMessage.Refused refused)
        {
            Log.ReleaseRefused(_log, name, refused.Reason);
        }

        return answer;
    }

    /// <summary>
    /// Releases every volume snapshot it holds, as the helper stops: a caller
    /// still reading one is about to lose its helper either way, and one left
    /// held would be left mounted until the next start reaps it. One that
    /// cannot be released is logged and left for that start.
    /// </summary>
    /// <returns>How many it released.</returns>
    public async Task<int> ReleaseEveryAsync()
    {
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            var released = 0;
            foreach (var (name, mechanism) in _held.ToArray())
            {
                try
                {
                    await mechanism.ReleaseAsync(name, CancellationToken.None).ConfigureAwait(false);
                    _held.Remove(name);
                    released++;
                    Log.Released(_log, name);
                }
                catch (Exception failure) when (failure is not OperationCanceledException)
                {
                    Log.NotReleasedAtStop(_log, name, failure);
                }
            }

            return released;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<HelperMessage> AnswerTakeAsync(string path, CancellationToken cancellationToken)
    {
        if (!Path.IsPathFullyQualified(path))
        {
            return new HelperMessage.Refused(Strings.FormatSnapshotKeeper_NotFull(path));
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_held.Count >= MostHeld)
            {
                return new HelperMessage.Refused(Strings.FormatSnapshotKeeper_Full(MostHeld.ToString(CultureInfo.InvariantCulture)));
            }

            var volume = describe(path);
            if (volume.Offer is VolumeSnapshotOffer.None none)
            {
                return new HelperMessage.Refused(none.Reason);
            }

            if (mechanisms.FirstOrDefault(mechanism => mechanism.Takes(volume.Offer)) is not { } chosen)
            {
                return new HelperMessage.Refused(Strings.FormatSnapshotKeeper_NoMechanism(volume.FileSystem));
            }

            var name = NameAt(time.GetUtcNow());
            var taken = await chosen.TakeAsync(volume, name, cancellationToken).ConfigureAwait(false);
            _held.Add(name, chosen);
            return new HelperMessage.Taken(name, taken.Root, taken.Base);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            return new HelperMessage.Refused(Strings.FormatSnapshotKeeper_NotTaken(failure.Message));
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<HelperMessage> AnswerReleaseAsync(string name, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_held.TryGetValue(name, out var mechanism))
            {
                return new HelperMessage.Refused(Strings.FormatSnapshotKeeper_NotHeld(name));
            }

            await mechanism.ReleaseAsync(name, cancellationToken).ConfigureAwait(false);
            _held.Remove(name);
            return new HelperMessage.Released(name);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            // It stays held, so it counts against the limit until a release or
            // the sweep that reaps it by name succeeds.
            return new HelperMessage.Refused(Strings.FormatSnapshotKeeper_NotReleased(name, failure.Message));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Releases every volume snapshot of the helper's prefix, as it starts: none can be anyone's now.</summary>
    /// <param name="cancellationToken">Cancels the reaping.</param>
    /// <returns>A task completing once each has been asked to go.</returns>
    public Task ReapAsync(CancellationToken cancellationToken) =>
        ReapAsync(_ => true, name => Log.ReapedLeftBehind(_log, name), cancellationToken);

    /// <summary>Releases every volume snapshot of the helper's prefix that has outlived <see cref="LongestHeld"/>, by the time in its name.</summary>
    /// <param name="cancellationToken">Cancels the reaping.</param>
    /// <returns>A task completing once each has been asked to go.</returns>
    public Task ReapExpiredAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        return ReapAsync(
            name => TakenAt(name) is not { } taken || now - taken > LongestHeld,
            name => Log.ReapedExpired(_log, name, LongestHeld),
            cancellationToken);
    }

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();

    /// <summary>A name for a volume snapshot taken now: the prefix, the time, and a random part no two share.</summary>
    private string NameAt(DateTimeOffset now)
    {
        string name;
        do
        {
            name = string.Create(
                CultureInfo.InvariantCulture,
                $"{NamePrefix}{now.UtcDateTime.ToString(Stamp, CultureInfo.InvariantCulture)}-{RandomNumberGenerator.GetHexString(8, lowercase: true)}");
        }
        while (_held.ContainsKey(name));

        return name;
    }

    /// <summary>When a volume snapshot of the helper's prefix was taken, by its name; null where its name gives no time.</summary>
    private static DateTimeOffset? TakenAt(string name) =>
        name.Length >= NamePrefix.Length + StampLength
        && DateTimeOffset.TryParseExact(
            name.AsSpan(NamePrefix.Length, StampLength),
            Stamp,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var taken)
            ? taken
            : null;

    private async Task ReapAsync(Func<string, bool> due, Action<string> reaped, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var mechanism in mechanisms)
            {
                foreach (var name in await mechanism.NamesAsync(cancellationToken).ConfigureAwait(false))
                {
                    if (!name.StartsWith(NamePrefix, StringComparison.Ordinal) || !due(name))
                    {
                        continue;
                    }

                    try
                    {
                        await mechanism.ReleaseAsync(name, cancellationToken).ConfigureAwait(false);
                        _held.Remove(name);
                        reaped(name);
                    }
                    catch (Exception failure) when (failure is not OperationCanceledException)
                    {
                        // Left for the next sweep, which asks by name again.
                        Log.NotReaped(_log, name, failure);
                    }
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>An account on the other end of the helper's boundary, as the operating system names it.</summary>
/// <param name="Account">A user id on Linux and macOS, a security identifier on Windows.</param>
/// <param name="Privileged">Whether it is root, the system, or an administrator.</param>
internal sealed record PeerAccount(string Account, bool Privileged);

/// <summary>Who the helper admits (ADR-0072 Amendment 3).</summary>
internal static class Admission
{
    /// <summary>
    /// Whether the helper admits a caller: the account it was started naming,
    /// or one holding privilege, which could take a volume snapshot itself.
    /// A caller the system will not name is refused.
    /// </summary>
    /// <param name="admitted">The account the helper was started naming.</param>
    /// <param name="peer">The caller, or null where the system would not name it.</param>
    /// <returns>Whether to read what it asks.</returns>
    public static bool Admits(string admitted, PeerAccount? peer) =>
        peer is not null && (peer.Privileged || string.Equals(peer.Account, admitted, StringComparison.Ordinal));
}
