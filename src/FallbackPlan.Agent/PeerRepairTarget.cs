using Bodu;
using FallbackPlan.Agent.Resources;
using FallbackPlan.Application;
using FallbackPlan.Protocol;
using FallbackPlan.Repository;
using FallbackPlan.Storage.Abstractions;

namespace FallbackPlan.Agent;

/// <summary>
/// A peer's replica as the target of a repair
/// ([ADR-0100](../../docs/adr/0100-a-peer-replaces-what-its-own-check-finds-damaged.md)):
/// a copy proven sound here is offered over a repair session, sent only if
/// the peer's own check of its copy asks for it, and proven again where it
/// landed over the retrieval session. The peer's verdict is a refusal or a
/// claim; only the read-back is a proof.
/// </summary>
/// <remarks>
/// Each session is dialled on first need and kept for the target's life, so
/// a repair of several blobs costs the peer one handshake of each kind, and
/// a repair that finds nothing to offer costs it none.
/// </remarks>
internal sealed class PeerRepairTarget : IRepairTarget, IAsyncDisposable
{
    private readonly ServiceRuntime _runtime;
    private readonly DestinationConfiguration _peer;
    private readonly ReadOnlyMemory<byte> _repositoryId;
    private readonly BackgroundPace? _pace;
    private PeerRepairClient? _repair;
    private PeerRetrievalClient? _retrieval;
    private IObjectStore? _landed;

    /// <summary>Creates the target.</summary>
    /// <param name="runtime">The service.</param>
    /// <param name="peer">The peer holding the damage.</param>
    /// <param name="repositoryId">The replica's repository.</param>
    /// <param name="pace">What both sessions to the peer are paced by — its transfer limit and the CPU limit — or null for none.</param>
    /// <param name="landed">
    /// A retrieval session's store already open on the replica, to prove
    /// what lands there; null to dial one when the first copy is taken.
    /// </param>
    public PeerRepairTarget(
        ServiceRuntime runtime, DestinationConfiguration peer, ReadOnlyMemory<byte> repositoryId,
        BackgroundPace? pace, IObjectStore? landed)
    {
        _runtime = runtime;
        _peer = peer;
        _repositoryId = repositoryId;
        _pace = pace;
        _landed = landed;
    }

    /// <inheritdoc/>
    public async ValueTask<RepairInstall> InstallAsync(
        ObjectKey key, IObjectStore candidate, long length, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(candidate);

        RepairVerdictCode verdict;
        try
        {
            _repair ??= await PeerRepairClient.DialAsync(_runtime, _peer, _repositoryId, _pace, cancellationToken)
                .ConfigureAwait(false);
            verdict = await _repair.OfferAsync(key.Value, length, cancellationToken).ConfigureAwait(false);
            if (verdict == RepairVerdictCode.Send)
            {
                await using var content = await ReplicaRepair.OpenAsync(candidate, key, cancellationToken)
                    .ConfigureAwait(false);
                verdict = await _repair.SendAsync(key.Value, content, length, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception
            is PeerProtocolException or IOException or System.Net.Sockets.SocketException
            or System.Security.Authentication.AuthenticationException)
        {
            // Nothing is known of the peer's copy after a session that broke,
            // so the key stays held and the next sync offers it again; the
            // broken session is not offered the next key.
            if (_repair is not null)
            {
                await _repair.DisposeAsync().ConfigureAwait(false);
                _repair = null;
            }

            return RepairInstall.Refused(Unasked(_peer.Name, exception));
        }

        return verdict switch
        {
            RepairVerdictCode.Replaced => RepairInstall.Done,
            RepairVerdictCode.NotHeld => RepairInstall.NoLongerHeld,
            _ => RepairInstall.Refused(Refusal(_peer.Name, verdict)),
        };
    }

    /// <summary>Why the peer named would not take a replacement, by the verdict its own check gave.</summary>
    internal static string Refusal(string destinationName, RepairVerdictCode verdict) => verdict switch
    {
        RepairVerdictCode.Intact => Strings.FormatPeerRepairTarget_CopyWhole(destinationName),
        RepairVerdictCode.LengthDiffers => Strings.FormatPeerRepairTarget_LengthDiffers(destinationName),
        _ => Strings.FormatPeerRepairTarget_LocatorGone(destinationName),
    };

    /// <summary>Why the peer named could not be asked to take a replacement, with what the session ended on.</summary>
    internal static string Unasked(string destinationName, Exception exception) =>
        Strings.FormatPeerRepairTarget_Unasked(destinationName, exception.Message);

    /// <inheritdoc/>
    public async ValueTask<IObjectStore> LandedAsync(CancellationToken cancellationToken)
    {
        if (_landed is null)
        {
            _retrieval = await PeerRetrievalClient.DialAsync(_runtime, _peer, _repositoryId, cancellationToken)
                .ConfigureAwait(false);
            _landed = PacedObjectStore.Over(new PeerRetrievalObjectStore(_retrieval), _pace);
        }

        return _landed;
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (_repair is not null)
        {
            await _repair.DisposeAsync().ConfigureAwait(false);
        }

        if (_retrieval is not null)
        {
            await _retrieval.DisposeAsync().ConfigureAwait(false);
        }
    }
}
