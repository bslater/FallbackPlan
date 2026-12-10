using FallbackPlan.Api;
using FallbackPlan.Filesystem;
using FallbackPlan.Filesystem.Local;

namespace FallbackPlan.Agent;

/// <summary>
/// What a draft's roots would be read through, said before the set is saved
/// (ADR-0072 Amendment 8): for each root, the volume the service's own
/// account finds it on, what that volume offers, and what the setting to
/// capture through a volume snapshot would give it.
/// </summary>
/// <remarks>
/// <para>
/// The probe is the service's, as its account, because that account is what
/// backs up. A root whose volume offers none is read live for the probe's
/// reason, whether or not the draft asks. Where the draft asks, the helper is
/// asked once for each kind the roots' volumes offer whether it takes that
/// kind, which probes nothing and takes nothing; a root is read through a
/// volume snapshot only where it does. Where it does not, where none is
/// installed or listening, where it refuses the caller, and where it does
/// not answer within <see cref="AnswerWithin"/>, the root is read live, in
/// the words a backup would give. Where the draft does not ask, the helper
/// is asked nothing.
/// </para>
/// <para>
/// The answer is by kind, not by volume: a take can still be refused for
/// the volume itself — a Btrfs subvolume beneath a folder not every account
/// may pass, a helper already holding all it holds — and a backup that is
/// says why on the set's status.
/// </para>
/// </remarks>
internal static class VolumeSnapshotReport
{
    /// <summary>
    /// How long a description is waited for. It is asked as a person types,
    /// and the helper answers it from what it holds, without waiting for a
    /// take being made; one not answered in this time is a helper whose every
    /// connection is held, or one that is not answering.
    /// </summary>
    internal static TimeSpan AnswerWithin { get; } = TimeSpan.FromSeconds(5);

    /// <summary>The helper as the report asks it, at its own address unless a test names another.</summary>
    /// <param name="address">The address; the helper's own where null.</param>
    /// <returns>The client.</returns>
    internal static SnapshotHelperClient Helper(string? address) => new(address) { AnswerWithin = AnswerWithin };

    /// <summary>Reports each root.</summary>
    /// <param name="roots">The draft's roots, as it declares them.</param>
    /// <param name="describe">The probe.</param>
    /// <param name="helper">The helper, where the draft asks; null where it does not.</param>
    /// <param name="cancellationToken">Cancels the report.</param>
    /// <returns>One descriptor for each root, in their order.</returns>
    internal static async ValueTask<IReadOnlyList<RootVolumeDescriptor>> DescribeAsync(
        IReadOnlyList<string> roots,
        Func<string, VolumeDescription> describe,
        ISnapshotHelper? helper,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(roots);
        ArgumentNullException.ThrowIfNull(describe);

        var volumes = roots
            .Select(root => Path.IsPathFullyQualified(root) ? describe(Path.GetFullPath(root)) : VolumeDescription.NotIdentified)
            .ToArray();

        var answers = new Dictionary<string, HelperMessage>(StringComparer.Ordinal);
        if (helper is not null)
        {
            foreach (var kind in volumes.Select(volume => volume.Offer.Kind).OfType<string>().Distinct(StringComparer.Ordinal))
            {
                answers[kind] = await AskAsync(helper, kind, cancellationToken).ConfigureAwait(false);
            }
        }

        return [.. roots.Select((root, index) => Report(root, volumes[index], helper is not null, answers))];
    }

    private static RootVolumeDescriptor Report(
        string root, VolumeDescription volume, bool asks, Dictionary<string, HelperMessage> answers)
    {
        RootVolumeDescriptor Read(bool? through, string? liveBecause) =>
            new(root, volume.MountPoint, volume.FileSystem, volume.Offer.Kind, through, liveBecause);

        if (volume.Offer is VolumeSnapshotOffer.None none)
        {
            return Read(asks ? false : null, none.Reason);
        }

        if (!asks)
        {
            return Read(null, null);
        }

        return answers[volume.Offer.Kind!] switch
        {
            HelperMessage.Takes takes when string.Equals(takes.Kind, volume.Offer.Kind, StringComparison.Ordinal) => Read(true, null),
            HelperMessage.Refused refused => Read(false, refused.Reason),
            _ => Read(false, SnapshotHelperUnavailableException.AnsweredOtherwise().Message),
        };
    }

    /// <summary>The helper's answer, or a refusal saying why it could not be asked.</summary>
    private static async ValueTask<HelperMessage> AskAsync(ISnapshotHelper helper, string kind, CancellationToken cancellationToken)
    {
        try
        {
            return await helper.AskAsync(new HelperMessage.Describe(kind), cancellationToken).ConfigureAwait(false);
        }
        catch (SnapshotHelperUnavailableException unavailable)
        {
            return new HelperMessage.Refused(unavailable.Message);
        }
    }
}
