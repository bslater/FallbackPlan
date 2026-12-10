using System.Runtime.Versioning;
using FallbackPlan.Filesystem;
using FallbackPlan.SnapshotHelper.Resources;

namespace FallbackPlan.SnapshotHelper;

/// <summary>
/// VSS's volume snapshot, behind the helper (ADR-0072 Amendment 9): a shadow
/// copy of the volume the probe's offer names, non-persistent and with no
/// writers, read where VSS makes it, through its own device.
/// </summary>
/// <remarks>
/// <para>
/// <b>Taken</b> in <c>VSS_CTX_FILE_SHARE_BACKUP</c>, as a copy backup: the
/// components are made and readied for a backup, the context and the backup
/// state set, a set begun with the volume in it, prepared, and taken, each
/// asynchronous call waited for and its status checked; then the shadow
/// copy's device is read from its properties and given a name of its own in
/// the object manager (<see cref="ShadowCopyName"/>). The root answered is
/// that name as a root, <c>\\?\FallbackPlan-ShadowCopy-{id}\</c>, and the
/// base the volume's mount point, so a root's read path is the name joined
/// with its path beyond the mount point. Nothing is mounted or exposed, and
/// nothing is written to a disk.
/// </para>
/// <para>
/// <b>Held</b> by holding the components that took it, under the keeper's
/// name, since VSS names no shadow copy: the name maps to the shadow copy's
/// id. <b>Released</b> by removing its name, deleting the shadow copy, then
/// releasing the components, which would release it anyway. Its name goes
/// with the process that holds its handle, however that process ends; the
/// shadow copy need not, since VSS keeps one whose requester died for as long
/// as it likes. Nothing yet records what this mechanism holds, so it names
/// only what it holds now: a helper starting reaps nothing it left, and the
/// sweep releases, by the time in its name, one held longer than a day.
/// </para>
/// <para>
/// The calls block for as long as VSS takes, seconds as a rule, so each take
/// and release runs on a thread-pool thread, which is in the multithreaded
/// apartment (<see cref="VssBackupComponents"/>). A take already begun runs
/// to its end, each wait bounded by <see cref="WaitWithin"/>.
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
internal sealed class VssMechanism : IVolumeSnapshotMechanism
{
    /// <summary>The longest one asynchronous call of a take is waited for before it is cancelled.</summary>
    private static readonly TimeSpan WaitWithin = TimeSpan.FromMinutes(2);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Held> _held = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public string Kind => "vss";

    /// <inheritdoc />
    public bool Takes(VolumeSnapshotOffer offer) => offer is VolumeSnapshotOffer.Vss;

    /// <inheritdoc />
    public async ValueTask<TakenVolumeSnapshot> TakeAsync(VolumeDescription volume, string name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(volume);
        var offer = (VolumeSnapshotOffer.Vss)volume.Offer;
        var mountPoint = volume.MountPoint ?? throw new IOException(Strings.FormatVssMechanism_NoMountPoint(offer.VolumeGuidPath));
        Vss.Require64Bit(Environment.Is64BitProcess);
        cancellationToken.ThrowIfCancellationRequested();

        var held = await Task.Run(() => Take(Vss.VolumeNameOf(offer.VolumeGuidPath)), CancellationToken.None).ConfigureAwait(false);
        lock (_gate)
        {
            _held[name] = held;
        }

        return new TakenVolumeSnapshot(held.Name.Root, mountPoint);
    }

    /// <inheritdoc />
    /// <remarks>A name it does not hold has nothing left to release: its shadow copy went with the components or the process that held it.</remarks>
    public async ValueTask ReleaseAsync(string name, CancellationToken cancellationToken)
    {
        Held? held;
        lock (_gate)
        {
            _held.Remove(name, out held);
        }

        if (held is not null)
        {
            await Task.Run(() => Release(held), CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    /// <remarks>Those it holds: a shadow copy another process took is that process's, and goes with it.</remarks>
    public ValueTask<IReadOnlyList<string>> NamesAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return ValueTask.FromResult<IReadOnlyList<string>>([.. _held.Keys]);
        }
    }

    /// <summary>The shadow copy held under a name, as VSS described it when it was taken, or null where none is.</summary>
    /// <param name="name">The keeper's name.</param>
    /// <returns>Its properties.</returns>
    internal ShadowCopyProperties? ShadowCopyOf(string name)
    {
        lock (_gate)
        {
            return _held.TryGetValue(name, out var held) ? held.Properties : null;
        }
    }

    private static Held Take(string volumeName)
    {
        var components = VssBackupComponents.Create();
        var begun = false;
        var made = false;
        var snapshot = Guid.Empty;
        try
        {
            components.InitializeForBackup();
            components.SetContext(Vss.FileShareBackup);
            components.SetBackupState(Vss.CopyBackup);
            _ = components.StartSnapshotSet();
            begun = true;
            snapshot = components.AddToSnapshotSet(volumeName);

            // No PrepareForBackup: it prepares the writers' components, and a
            // set taken with no writers has none, so VSS refuses it as out of
            // sequence (VSS_E_BAD_STATE).
            components.DoSnapshotSet(WaitWithin);
            made = true;
            var properties = components.GetSnapshotProperties(snapshot);
            return properties.DeviceObject is null
                ? throw new IOException(Strings.FormatVssMechanism_NoDeviceObject(snapshot))
                : new Held(components, snapshot, properties, ShadowCopyName.Create(snapshot, properties.DeviceObject));
        }
        catch (Exception failure)
        {
            // What was begun is given back: a set begun and not taken is
            // aborted, as VSS asks, and a shadow copy taken is deleted. The
            // release after either deletes whatever is left.
            var then = made ? components.TryDeleteSnapshot(snapshot) : begun ? components.TryAbortBackup() : null;
            components.Dispose();
            if (then is null)
            {
                throw;
            }

            throw new IOException(Strings.FormatVss_AndThen(failure.Message, then), failure);
        }
    }

    private static void Release(Held held)
    {
        // The name first, so that nothing reads through it while the shadow
        // copy it names is being deleted.
        held.Name.Dispose();
        try
        {
            held.Components.DeleteSnapshot(held.SnapshotId);
        }
        finally
        {
            held.Components.Dispose();
        }
    }

    /// <summary>
    /// A shadow copy held: the components that took it, the id they gave it,
    /// its properties, its device among them, and the name its root is read
    /// through.
    /// </summary>
    private sealed record Held(VssBackupComponents Components, Guid SnapshotId, ShadowCopyProperties Properties, ShadowCopyName Name);
}
