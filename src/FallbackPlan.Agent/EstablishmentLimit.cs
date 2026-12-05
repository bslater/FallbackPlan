using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace FallbackPlan.Agent;

/// <summary>
/// How many connections a peer listener holds that are not yet established
/// (ADR-0225 Amendment 1): <see cref="InAll"/>, and
/// <see cref="FromOneSource"/> of them from one source. A connection is
/// established once its session is open; until then, or until it ends, it
/// holds a place.
/// </summary>
/// <remarks>
/// A party that never authenticates can hold each place for at most the
/// establishment deadline a step, so these bound what it holds of the
/// listener. The share for one source is what keeps it from holding them
/// all; the most in all is what keeps many sources from holding the process.
/// </remarks>
internal sealed class EstablishmentLimit
{
    /// <summary>The most connections not yet established a listener holds.</summary>
    public const int InAll = 64;

    /// <summary>The most of them a listener holds from one source (<see cref="SourceOf"/>).</summary>
    public const int FromOneSource = 8;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, int> _bySource = new(StringComparer.Ordinal);
    private int _held;

    /// <summary>Why an arrival was refused a place.</summary>
    public enum Refusal
    {
        /// <summary>Its source already holds <see cref="FromOneSource"/>.</summary>
        SourceFull,

        /// <summary>The listener already holds <see cref="InAll"/>.</summary>
        Full,
    }

    /// <summary>
    /// The source a connection from <paramref name="address"/> counts
    /// against: an IPv4 address itself, mapped into IPv6 or not, and an IPv6
    /// address's sixty-four-bit prefix, which is what one network is given.
    /// </summary>
    /// <param name="address">The address the connection came from.</param>
    /// <returns>A name for the source, equal for addresses that share one.</returns>
    public static string SourceOf(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        Span<byte> bytes = stackalloc byte[16];
        address.TryWriteBytes(bytes, out _);
        return string.Create(
            CultureInfo.InvariantCulture, $"{BinaryPrimitives.ReadUInt64BigEndian(bytes):x16}/64");
    }

    /// <summary>
    /// Holds a place for a connection from <paramref name="address"/>, or
    /// says why there is none.
    /// </summary>
    /// <param name="address">The address the connection came from.</param>
    /// <param name="held">How many the listener held, in all or from the source, when it refused; 0 when it did not.</param>
    /// <param name="refusal">Why there is no place, when there is none.</param>
    /// <returns>The place, let go when disposed; null when there is none.</returns>
    public IDisposable? TryHold(IPAddress address, out int held, out Refusal refusal)
    {
        var source = SourceOf(address);
        lock (_gate)
        {
            var fromSource = _bySource.GetValueOrDefault(source);
            if (fromSource >= FromOneSource)
            {
                (held, refusal) = (fromSource, Refusal.SourceFull);
                return null;
            }

            if (_held >= InAll)
            {
                (held, refusal) = (_held, Refusal.Full);
                return null;
            }

            _bySource[source] = fromSource + 1;
            _held++;
        }

        (held, refusal) = (0, default);
        return new Place(this, source);
    }

    private void LetGo(string source)
    {
        lock (_gate)
        {
            _held--;
            var fromSource = _bySource[source] - 1;
            if (fromSource == 0)
            {
                _bySource.Remove(source);
            }
            else
            {
                _bySource[source] = fromSource;
            }
        }
    }

    private sealed class Place(EstablishmentLimit limit, string source) : IDisposable
    {
        private int _letGo;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _letGo, 1) == 0)
            {
                limit.LetGo(source);
            }
        }
    }
}
