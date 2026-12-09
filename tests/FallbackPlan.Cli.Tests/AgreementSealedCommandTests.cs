using System.Security.Cryptography;
using System.Text.RegularExpressions;
using FallbackPlan.Domain;
using FallbackPlan.Repository.Format.Descriptor;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Packing;

namespace FallbackPlan.Cli.Tests;

/// <summary>
/// Format 12 on request
/// ([ADR-0235](../../docs/adr/0235-format-12-one-key-agreement-seals-a-blobs-record-keys.md)):
/// <c>init --format-version 12</c> creates a repository whose descriptor
/// lists <c>blob-sealing-agreements</c>, a backup into it stamps its data
/// blobs 12 and seals each blob's record keys under one agreement, and the
/// file restores byte for byte. A store walking a blob's framing without any
/// key reads the one ephemeral public key its records' shares carry.
/// Establishes FR-ARCH-012 for a repository created at format 12; the
/// default is format 11's, which <c>Hosts.Tests/CreatedFormatTests</c> pins.
/// </summary>
[TestClass]
public sealed class AgreementSealedCommandTests : IDisposable
{
    private readonly CliHarness _cli = new();

    public void Dispose() => _cli.Dispose();

    [TestMethod]
    public async Task Init_AtFormatTwelve_BacksUpAndRestoresAFileWhoseBlobsRecordsShareOneKey()
    {
        var created = await _cli.RunWithoutStateAsync("init", "--acknowledge-loss", "--format-version", "12");
        Assert.AreEqual(0, created.ExitCode, created.All);

        var descriptor = await File.ReadAllBytesAsync(
            Path.Combine(_cli.RepositoryPath, "repository-format"), CancellationToken.None);
        Assert.IsInstanceOfType<DescriptorParseResult.Ok>(RepositoryDescriptorCodec.Parse(descriptor), out var ok);
        Assert.AreEqual((ushort)12, ok.Descriptor.FormatVersion);
        Assert.Contains(RepositoryDescriptorCodec.FeatureBlobSealingAgreements, ok.Descriptor.RequiredFeatures);

        // Incompressible and several segments long, so one data blob holds
        // several records.
        var content = RandomNumberGenerator.GetBytes(5 * 1024 * 1024 + 4321);
        var source = _cli.WriteFile("agreed/large.bin", "");
        await File.WriteAllBytesAsync(source, content, CancellationToken.None);

        var backup = await _cli.RunAsync("backup", Path.GetDirectoryName(source)!);
        Assert.AreEqual(0, backup.ExitCode, backup.All);

        var snapshots = await _cli.RunAsync("snapshots");
        var snapshot = Regex.Match(snapshots.Output, @"\b[0-9a-f]{32}\b");
        Assert.IsTrue(snapshot.Success, snapshots.All);

        var destination = Path.Combine(_cli.WorkPath, "restored.bin");
        var restore = await _cli.RunAsync("restore-file", "--snapshot", snapshot.Value, "--output", destination);
        Assert.AreEqual(0, restore.ExitCode, restore.All);
        CollectionAssert.AreEqual(content, await File.ReadAllBytesAsync(destination, CancellationToken.None));

        var dataBlobs = Directory.EnumerateFiles(
                Path.Combine(_cli.RepositoryPath, "blobs", "data"), "*", SearchOption.AllDirectories)
            .Where(file => !file.Contains(".fbp-tmp", StringComparison.Ordinal))
            .ToList();
        Assert.IsNotEmpty(dataBlobs);

        var ephemerals = new List<string>();
        foreach (var path in dataBlobs)
        {
            var bytes = await File.ReadAllBytesAsync(path, CancellationToken.None);
            var shares = SharesWalkedWithoutAKey(bytes);
            Assert.IsNotEmpty(shares);
            Assert.HasCount(1, shares.Select(share => Convert.ToHexString(share, 0, 32)).Distinct());
            ephemerals.Add(Convert.ToHexString(shares[0], 0, 32));
        }

        Assert.IsTrue(
            Directory.EnumerateFiles(Path.Combine(_cli.RepositoryPath, "blobs", "data"), "*", SearchOption.AllDirectories)
                .Select(path => File.ReadAllBytes(path))
                .Any(bytes => SharesWalkedWithoutAKey(bytes).Count > 1),
            "some data blob holds several records");
        Assert.HasCount(dataBlobs.Count, ephemerals.Distinct());
    }

    /// <summary>
    /// A data blob's records' shares, read the way a store reads them: the
    /// envelope, then each header's stored length to the next, as far as the
    /// footer the locator names.
    /// </summary>
    private static List<byte[]> SharesWalkedWithoutAKey(byte[] bytes)
    {
        var envelope = BlobEnvelope.Parse(bytes);
        Assert.AreEqual((ushort)12, envelope.FormatVersion, "a format-12 repository stamps its data blobs 12");

        var footer = (long)FooterLocator.Parse(bytes.AsSpan(bytes.Length - FooterLocator.Length), bytes.Length).FooterOffset;
        var shares = new List<byte[]>();
        long offset = envelope.EnvelopeLength;
        while (offset < footer)
        {
            var header = RecordHeader.Parse(bytes.AsSpan((int)offset, RecordHeader.Length), envelope.FormatVersion);
            Assert.AreEqual(ObjectType.SegmentRecord, header.ObjectType);
            shares.Add(bytes.AsSpan(
                (int)offset + RecordHeader.Length + RecordFraming.SealedKeyOffset, SealedRecordKey.SealedLength).ToArray());
            offset += RecordFraming.RecordLength(envelope.FormatVersion, BlobClass.Data, header.StoredLength);
        }

        Assert.AreEqual(footer, offset);
        return shares;
    }
}
