using System.Buffers.Binary;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Packing;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// A stored checkpoint's cleartext prefix, as a test reads and writes it in a
/// replica's folder: the writer at bytes 48 to 64, and the number it drew,
/// big-endian, at bytes 64 to 72.
/// </summary>
internal static class CheckpointObjects
{
    private const int WriterAt = 48;
    private const int CounterAt = 64;

    /// <summary>A writer no test's service is: what a second device writing the same repository would be.</summary>
    public static readonly byte[] AnotherWriter = Enumerable.Repeat((byte)0x5A, 16).ToArray();

    /// <summary>The number a stored checkpoint drew.</summary>
    public static ulong CounterOf(string path) =>
        BinaryPrimitives.ReadUInt64BigEndian(Prefix(path).AsSpan(CounterAt));

    /// <summary>The writer a stored checkpoint names.</summary>
    public static byte[] WriterOf(string path) => Prefix(path)[WriterAt..CounterAt];

    /// <summary>
    /// A copy of the checkpoint at <paramref name="key"/> under
    /// <paramref name="root"/>, at a key of its own in the same generation,
    /// its prefix naming <paramref name="writer"/> and <paramref name="counter"/>.
    /// </summary>
    /// <returns>The copy's key.</returns>
    public static string PlantBeside(string root, string key, byte[] writer, ulong counter)
    {
        var fresh = MetadataStoreKeys.IndexCheckpoint(1, CheckpointId.NewRandom()).Value;
        var planted = key[..(key.LastIndexOf('/') + 1)] + fresh[(fresh.LastIndexOf('/') + 1)..];
        File.Copy(Path.Combine(root, key), Path.Combine(root, planted));
        Rewrite(Path.Combine(root, planted), writer, counter);
        return planted;
    }

    /// <summary>
    /// Puts <paramref name="writer"/> and <paramref name="counter"/> in the
    /// prefix of the checkpoint at <paramref name="path"/>. Nothing in the
    /// product changes the bytes behind a checkpoint's key; a test does, to
    /// see whether a pass reads them.
    /// </summary>
    public static void Rewrite(string path, byte[] writer, ulong counter)
    {
        var bytes = File.ReadAllBytes(path);
        writer.CopyTo(bytes.AsSpan(WriterAt, CounterAt - WriterAt));
        BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(CounterAt, 8), counter);
        File.WriteAllBytes(path, bytes);
    }

    private static byte[] Prefix(string path) => File.ReadAllBytes(path)[..StandaloneRecordFraming.PrefixLength];
}
