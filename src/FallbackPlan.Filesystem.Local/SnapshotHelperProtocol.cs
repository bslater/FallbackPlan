using Bodu;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using FallbackPlan.Filesystem.Local.Resources;

namespace FallbackPlan.Filesystem.Local;

/// <summary>
/// One message of the snapshot helper's protocol (ADR-0072 Amendment 3): a
/// request the agent sends, or the helper's answer to it.
/// </summary>
public abstract record HelperMessage
{
    private HelperMessage()
    {
    }

    /// <summary>Asks for a volume snapshot of the volume holding a path. The path is all a caller names.</summary>
    /// <param name="Path">A full path, where a root is declared.</param>
    public sealed record Take(string Path) : HelperMessage;

    /// <summary>Asks the helper to release a volume snapshot it took.</summary>
    /// <param name="Name">The name it answered when it took it.</param>
    public sealed record Release(string Name) : HelperMessage;

    /// <summary>A volume snapshot taken.</summary>
    /// <param name="Name">Its name, by which it is released.</param>
    /// <param name="Root">Where it can be read from.</param>
    /// <param name="Base">
    /// The mount point or subvolume root a path's part beyond which is the
    /// same path beneath <paramref name="Root"/>.
    /// </param>
    public sealed record Taken(string Name, string Root, string Base) : HelperMessage;

    /// <summary>A volume snapshot released.</summary>
    /// <param name="Name">Its name.</param>
    public sealed record Released(string Name) : HelperMessage;

    /// <summary>
    /// Asks whether the helper takes volume snapshots of a kind at all
    /// (ADR-0072 Amendment 8). It names no path, so nothing is probed, and
    /// nothing is taken.
    /// </summary>
    /// <param name="Kind">The kind, as an offer names it.</param>
    public sealed record Describe(string Kind) : HelperMessage;

    /// <summary>The helper takes volume snapshots of the kind asked about.</summary>
    /// <param name="Kind">The kind.</param>
    public sealed record Takes(string Kind) : HelperMessage;

    /// <summary>A request refused.</summary>
    /// <param name="Reason">Why, in words a person can act on.</param>
    public sealed record Refused(string Reason) : HelperMessage;
}

/// <summary>
/// The snapshot helper's protocol (ADR-0072 Amendment 3): its own, small and
/// versioned, and nothing of the client-service contract.
/// </summary>
/// <remarks>
/// <para>
/// A message is one frame: four bytes giving the length of what follows, most
/// significant first, then that many bytes of one JSON object whose values are
/// strings but for <c>version</c>, a number. A request names a verb and its
/// one argument — <c>{"version":1,"take":"/home"}</c>,
/// <c>{"version":1,"release":"&lt;name&gt;"}</c>,
/// <c>{"version":1,"describe":"btrfs"}</c> — and an answer says what
/// happened: <c>taken</c> with <c>root</c> and <c>base</c>,
/// <c>released</c>, <c>takes</c> naming the kind described, or
/// <c>refused</c> with the reason.
/// </para>
/// <para>
/// <c>describe</c> came after the protocol's first release (ADR-0072
/// Amendment 8) and kept its version: a helper from before it refuses it as
/// it refuses any request outside its protocol, which a caller reads as it
/// reads any refusal, as a reason to read live.
/// </para>
/// <para>
/// A reader takes only those shapes: one object, no member twice, no member
/// the message does not have, no empty value, nothing after the object, and
/// no kind but those <see cref="VolumeSnapshotOffer.Kinds"/> names. A
/// frame longer than <see cref="MaximumFrameBytes"/> is refused before any of
/// it is read. Whatever else arrives is a <see cref="HelperProtocolException"/>.
/// </para>
/// </remarks>
public static class SnapshotHelperProtocol
{
    /// <summary>The protocol's version: what every message carries, and the only one either side reads.</summary>
    public const int Version = 1;

    /// <summary>The longest message either side reads, in bytes: room for the longest path Windows names, three bytes to a character.</summary>
    public const int MaximumFrameBytes = 128 * 1024;

    private static readonly JsonReaderOptions Strict = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = 2,
    };

    /// <summary>Writes one message as a frame.</summary>
    /// <param name="stream">The connection.</param>
    /// <param name="message">The message.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task completing once the frame is written.</returns>
    public static async ValueTask WriteAsync(Stream stream, HelperMessage message, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(stream);
        var frame = Encode(message);
        await stream.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads one request: <see cref="HelperMessage.Take"/>, <see cref="HelperMessage.Release"/> or <see cref="HelperMessage.Describe"/>.</summary>
    /// <param name="stream">The connection.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The request, or null where the connection ended before a frame began.</returns>
    /// <exception cref="HelperProtocolException">What arrived is not a request of this version.</exception>
    public static async ValueTask<HelperMessage?> ReadRequestAsync(Stream stream, CancellationToken cancellationToken) =>
        await ReadFrameAsync(stream, cancellationToken).ConfigureAwait(false) is { } frame ? DecodeRequest(frame) : null;

    /// <summary>Reads one answer: <see cref="HelperMessage.Taken"/>, <see cref="HelperMessage.Released"/>, <see cref="HelperMessage.Takes"/> or <see cref="HelperMessage.Refused"/>.</summary>
    /// <param name="stream">The connection.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The answer, or null where the connection ended before a frame began.</returns>
    /// <exception cref="HelperProtocolException">What arrived is not an answer of this version.</exception>
    public static async ValueTask<HelperMessage?> ReadAnswerAsync(Stream stream, CancellationToken cancellationToken) =>
        await ReadFrameAsync(stream, cancellationToken).ConfigureAwait(false) is { } frame ? Decode(frame, request: false) : null;

    /// <summary>
    /// Reads one frame's bytes, unread as a message: what a helper reads on
    /// Windows before it asks who its caller is, since a pipe names its
    /// client only once something has been read from it.
    /// </summary>
    /// <param name="stream">The connection.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The frame's body, or null where the connection ended before a frame began.</returns>
    /// <exception cref="HelperProtocolException">The frame is too long, or ended before its length.</exception>
    public static async ValueTask<byte[]?> ReadFrameAsync(Stream stream, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(stream);

        var prefix = new byte[4];
        var read = await ReadFullyAsync(stream, prefix, cancellationToken).ConfigureAwait(false);
        if (read == 0)
        {
            return null;
        }

        if (read < prefix.Length)
        {
            throw new HelperProtocolException(Strings.SnapshotHelperProtocol_CutShort);
        }

        var length = BinaryPrimitives.ReadUInt32BigEndian(prefix);
        if (length is 0 or > MaximumFrameBytes)
        {
            throw new HelperProtocolException(Strings.FormatSnapshotHelperProtocol_TooLong(
                length.ToString(CultureInfo.InvariantCulture), MaximumFrameBytes.ToString(CultureInfo.InvariantCulture)));
        }

        var body = new byte[length];
        if (await ReadFullyAsync(stream, body, cancellationToken).ConfigureAwait(false) < body.Length)
        {
            throw new HelperProtocolException(Strings.SnapshotHelperProtocol_CutShort);
        }

        return body;
    }

    /// <summary>Reads a frame's body as a request: <see cref="HelperMessage.Take"/>, <see cref="HelperMessage.Release"/> or <see cref="HelperMessage.Describe"/>.</summary>
    /// <param name="frame">The body, as <see cref="ReadFrameAsync"/> read it.</param>
    /// <returns>The request.</returns>
    /// <exception cref="HelperProtocolException">The body is not a request of this version.</exception>
    public static HelperMessage DecodeRequest(byte[] frame)
    {
        ThrowHelper.ThrowIfNull(frame);
        return Decode(frame, request: true);
    }

    private static byte[] Encode(HelperMessage message)
    {
        ThrowHelper.ThrowIfNull(message);
        using var buffer = new MemoryStream();
        buffer.Write([0, 0, 0, 0]);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", Version);
            switch (message)
            {
                case HelperMessage.Take take:
                    writer.WriteString("take", take.Path);
                    break;
                case HelperMessage.Release release:
                    writer.WriteString("release", release.Name);
                    break;
                case HelperMessage.Describe describe:
                    writer.WriteString("describe", describe.Kind);
                    break;
                case HelperMessage.Taken taken:
                    writer.WriteString("taken", taken.Name);
                    writer.WriteString("root", taken.Root);
                    writer.WriteString("base", taken.Base);
                    break;
                case HelperMessage.Released released:
                    writer.WriteString("released", released.Name);
                    break;
                case HelperMessage.Takes takes:
                    writer.WriteString("takes", takes.Kind);
                    break;
                case HelperMessage.Refused refused:
                    writer.WriteString("refused", refused.Reason);
                    break;
            }

            writer.WriteEndObject();
        }

        var frame = buffer.ToArray();
        var length = frame.Length - 4;
        if (length > MaximumFrameBytes)
        {
            throw new HelperProtocolException(Strings.FormatSnapshotHelperProtocol_TooLong(
                length.ToString(CultureInfo.InvariantCulture), MaximumFrameBytes.ToString(CultureInfo.InvariantCulture)));
        }

        BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)length);
        return frame;
    }

    private static HelperMessage Decode(byte[] body, bool request)
    {
        var members = Members(body);

        if (!members.TryGetValue("version", out var version) || version.Number is not { } number)
        {
            throw new HelperProtocolException(Strings.SnapshotHelperProtocol_NoVersion);
        }

        if (number != Version)
        {
            throw new HelperProtocolException(Strings.FormatSnapshotHelperProtocol_OtherVersion(
                Version.ToString(CultureInfo.InvariantCulture), number.ToString(CultureInfo.InvariantCulture)));
        }

        string Text(string name) =>
            members.TryGetValue(name, out var value) && value.Text is { Length: > 0 } text && !text.Contains('\0', StringComparison.Ordinal)
                ? text
                : throw new HelperProtocolException(Strings.FormatSnapshotHelperProtocol_Empty(name));

        bool Exactly(params string[] names) =>
            members.Count == names.Length + 1 && Array.TrueForAll(names, members.ContainsKey);

        string Kind(string name) =>
            Text(name) is var kind && VolumeSnapshotOffer.Kinds.Contains(kind, StringComparer.Ordinal)
                ? kind
                : throw new HelperProtocolException(Strings.FormatSnapshotHelperProtocol_NotAKind(name));

        if (request)
        {
            return Exactly("take") ? new HelperMessage.Take(Text("take"))
                : Exactly("release") ? new HelperMessage.Release(Text("release"))
                : Exactly("describe") ? new HelperMessage.Describe(Kind("describe"))
                : throw new HelperProtocolException(Strings.SnapshotHelperProtocol_NotARequest);
        }

        return Exactly("taken", "root", "base") ? new HelperMessage.Taken(Text("taken"), Text("root"), Text("base"))
            : Exactly("released") ? new HelperMessage.Released(Text("released"))
            : Exactly("takes") ? new HelperMessage.Takes(Kind("takes"))
            : Exactly("refused") ? new HelperMessage.Refused(Text("refused"))
            : throw new HelperProtocolException(Strings.SnapshotHelperProtocol_NotAnAnswer);
    }

    /// <summary>The object's members, each a string or a whole number, read strictly.</summary>
    private static Dictionary<string, (string? Text, long? Number)> Members(byte[] body)
    {
        var members = new Dictionary<string, (string? Text, long? Number)>(StringComparer.Ordinal);
        try
        {
            var reader = new Utf8JsonReader(body, Strict);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                throw new HelperProtocolException(Strings.SnapshotHelperProtocol_NotOneObject);
            }

            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var name = reader.GetString()!;
                if (!reader.Read())
                {
                    throw new HelperProtocolException(Strings.SnapshotHelperProtocol_NotOneObject);
                }

                (string? Text, long? Number) value = reader.TokenType switch
                {
                    JsonTokenType.String => (reader.GetString(), null),
                    JsonTokenType.Number when reader.TryGetInt64(out var whole) => (null, whole),
                    _ => throw new HelperProtocolException(Strings.FormatSnapshotHelperProtocol_NotAValue(name)),
                };

                if (!members.TryAdd(name, value))
                {
                    throw new HelperProtocolException(Strings.FormatSnapshotHelperProtocol_Twice(name));
                }
            }

            if (reader.TokenType != JsonTokenType.EndObject || reader.Read())
            {
                throw new HelperProtocolException(Strings.SnapshotHelperProtocol_NotOneObject);
            }
        }
        catch (JsonException exception)
        {
            throw new HelperProtocolException(Strings.SnapshotHelperProtocol_NotOneObject, exception);
        }
        catch (InvalidOperationException exception)
        {
            // A string escaping half a surrogate pair is well-formed JSON and
            // no string at all.
            throw new HelperProtocolException(Strings.SnapshotHelperProtocol_NotOneObject, exception);
        }

        return members;
    }

    private static async ValueTask<int> ReadFullyAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var filled = 0;
        while (filled < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(filled), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            filled += read;
        }

        return filled;
    }
}

/// <summary>A message outside the snapshot helper's protocol: malformed, too long, cut short, or of another version.</summary>
public sealed class HelperProtocolException : Exception
{
    /// <summary>Creates the exception.</summary>
    public HelperProtocolException()
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">What was wrong with the message.</param>
    public HelperProtocolException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">What was wrong with the message.</param>
    /// <param name="innerException">The reader's own complaint.</param>
    public HelperProtocolException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
