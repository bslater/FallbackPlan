using System.Runtime.Versioning;
using FallbackPlan.Filesystem;
using FallbackPlan.SnapshotHelper.Resources;

namespace FallbackPlan.SnapshotHelper;

/// <summary>
/// VSS's volume snapshot, behind the helper (ADR-0072 Amendment 9): a shadow
/// copy of the volume the probe's offer names, non-persistent and with no
/// writers, read where VSS makes it, through its own device, and recorded
/// until it is deleted (Amendment 10).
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
/// <b>Recorded</b> under the keeper's name (<see cref="IShadowCopyRecords"/>)
/// once the set gives the shadow copy its id and before VSS is asked to make
/// it, so a helper that dies while VSS makes it leaves the record; a take
/// whose record cannot be written fails and gives back what it began. A take
/// that fails afterwards leaves its record too: the next to reap it finds the
/// shadow copy gone where the take gave it back.
/// </para>
/// <para>
/// <b>Held</b> by holding the components that took it, under the keeper's
/// name, since VSS names no shadow copy. <b>Released</b> by removing its name,
/// deleting the shadow copy, then releasing the components, which would
/// release it anyway; and then its record is removed. Its name goes with the
/// process that holds its handle, however that process ends; the shadow copy
/// need not, since VSS keeps one whose requester died for as long as it
/// likes. So the mechanism names what it holds and what is recorded, and a
/// name only recorded, as one a helper that died left, is released by
/// deleting its shadow copy by id from components of its own. A shadow copy
/// VSS no longer has is gone, and its record is removed as for one deleted; a
/// delete that fails leaves the record for the next start or sweep.
/// </para>
/// <para>
/// The calls block for as long as VSS takes, seconds as a rule, so each take
/// and release runs on a thread-pool thread, which is in the multithreaded
/// apartment (<see cref="VssBackupComponents"/>). A take already begun runs
/// to its end, each wait bounded by <see cref="WaitWithin"/>.
/// </para>
/// </remarks>
internal sealed class VssMechanism : IVolumeSnapshotMechanism
{
    /// <summary>The longest one asynchronous call of a take is waited for before it is cancelled.</summary>
    private static readonly TimeSpan WaitWithin = TimeSpan.FromMinutes(2);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, HeldShadowCopy> _held = new(StringComparer.Ordinal);
    private readonly IShadowCopyRecords _records;
    private readonly Func<string, Action<Guid>, HeldShadowCopy> _take;
    private readonly Action<Guid> _delete;

    /// <summary>The mechanism, taking through VSS and recording in a store.</summary>
    /// <param name="records">Where what it holds is recorded.</param>
    [SupportedOSPlatform("windows")]
    public VssMechanism(IShadowCopyRecords records)
        : this(records, Take, DeleteById)
    {
    }

    /// <summary>The mechanism, with what it asks VSS to do given.</summary>
    /// <param name="records">Where what it holds is recorded.</param>
    /// <param name="take">
    /// Takes a shadow copy of a volume, named as <c>AddToSnapshotSet</c> takes
    /// it, calling the action given with the shadow copy's id before it is
    /// made, and giving back what it began where it fails.
    /// </param>
    /// <param name="delete">Deletes a shadow copy by its id, from components of its own.</param>
    internal VssMechanism(IShadowCopyRecords records, Func<string, Action<Guid>, HeldShadowCopy> take, Action<Guid> delete)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(take);
        ArgumentNullException.ThrowIfNull(delete);
        _records = records;
        _take = take;
        _delete = delete;
    }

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

        var held = await Task.Run(
            () => _take(Vss.VolumeNameOf(offer.VolumeGuidPath), snapshot => _records.Write(name, snapshot)),
            CancellationToken.None).ConfigureAwait(false);
        lock (_gate)
        {
            _held[name] = held;
        }

        return new TakenVolumeSnapshot(held.Root, mountPoint);
    }

    /// <inheritdoc />
    /// <remarks>A name neither held nor recorded has nothing left to release.</remarks>
    public async ValueTask ReleaseAsync(string name, CancellationToken cancellationToken)
    {
        HeldShadowCopy? held;
        lock (_gate)
        {
            _held.Remove(name, out held);
        }

        if (held is not null)
        {
            await Task.Run(() => Gone(held.Release), CancellationToken.None).ConfigureAwait(false);
        }
        else if (_records.Read().TryGetValue(name, out var left))
        {
            await Task.Run(() => Gone(() => _delete(left)), CancellationToken.None).ConfigureAwait(false);
        }
        else
        {
            return;
        }

        _records.Remove(name);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Those it holds, and those recorded, which a helper that died left.
    /// Records it cannot read are passed over, as Btrfs's mechanism passes
    /// over a file system it cannot reach, and what they name waits for a
    /// start or a sweep that can; a take, which must record, fails saying why.
    /// </remarks>
    public ValueTask<IReadOnlyList<string>> NamesAsync(CancellationToken cancellationToken)
    {
        IEnumerable<string> recorded;
        try
        {
            recorded = _records.Read().Keys;
        }
        catch (IOException)
        {
            recorded = [];
        }

        lock (_gate)
        {
            return ValueTask.FromResult<IReadOnlyList<string>>([.. _held.Keys.Union(recorded, StringComparer.Ordinal)]);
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

    /// <summary>Deletes a shadow copy, taking one VSS no longer has for one deleted.</summary>
    private static void Gone(Action delete)
    {
        try
        {
            delete();
        }
        catch (IOException failure) when (Vss.IsNotFound(failure))
        {
            // Deleted already: by VSS, or by the give-back of a take that failed.
        }
    }

    [SupportedOSPlatform("windows")]
    private static HeldShadowCopy Take(string volumeName, Action<Guid> record)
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

            // Before VSS makes it, so that a helper dying while it does
            // leaves the record of what it may leave.
            record(snapshot);

            // No PrepareForBackup: it prepares the writers' components, and a
            // set taken with no writers has none, so VSS refuses it as out of
            // sequence (VSS_E_BAD_STATE).
            components.DoSnapshotSet(WaitWithin);
            made = true;
            var properties = components.GetSnapshotProperties(snapshot);
            if (properties.DeviceObject is null)
            {
                throw new IOException(Strings.FormatVssMechanism_NoDeviceObject(snapshot));
            }

            var name = ShadowCopyName.Create(snapshot, properties.DeviceObject);
            return new HeldShadowCopy(properties, name.Root, () => Release(components, snapshot, name));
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

    [SupportedOSPlatform("windows")]
    private static void Release(VssBackupComponents components, Guid snapshot, ShadowCopyName name)
    {
        // The name first, so that nothing reads through it while the shadow
        // copy it names is being deleted.
        name.Dispose();
        try
        {
            components.DeleteSnapshot(snapshot);
        }
        finally
        {
            components.Dispose();
        }
    }

    /// <summary>Deletes a shadow copy another helper's components took, by its id, from components of its own.</summary>
    [SupportedOSPlatform("windows")]
    private static void DeleteById(Guid snapshot)
    {
        using var components = VssBackupComponents.Create();
        components.InitializeForBackup();
        components.SetContext(Vss.FileShareBackup);
        components.DeleteSnapshot(snapshot);
    }
}

/// <summary>
/// A shadow copy held: its properties as VSS described them, its id and its
/// device among them; the root its name gives it; and what releases it, its
/// name, the shadow copy and the components that took it.
/// </summary>
/// <param name="Properties">Its properties.</param>
/// <param name="Root">Its root, through its name.</param>
/// <param name="Release">Releases it. A shadow copy VSS no longer has fails as not found.</param>
internal sealed record HeldShadowCopy(ShadowCopyProperties Properties, string Root, Action Release);
