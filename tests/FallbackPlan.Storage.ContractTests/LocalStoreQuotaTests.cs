using System.Runtime.InteropServices;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;

namespace FallbackPlan.Storage.ContractTests;

/// <summary>
/// A local destination whose volume holds this account to a quota says so
/// when the quota refuses a put, as an object store over its quota does, and
/// apart from a volume with no room left (FR-QUOTA-001, FR-QUOTA-002;
/// ADR-0012 Amendment 9): a refusal by the quota is
/// <see cref="StoreQuotaExceededException"/>, naming the object and the
/// volume, where a full volume is <see cref="StoreFullException"/> and any
/// other fault is neither.
/// </summary>
/// <remarks>
/// No suite here can cross a real quota: root and an elevated account are
/// not held to one, and a runner's volumes keep none. So these hold the
/// store's reading of the platform's own answers. The code it reads as a
/// quota is the one the platform names a quota, and the one it reads as no
/// room the one the platform names so, each by the platform's own message
/// for it; and an answer that carries it, as .NET raises one, is told apart
/// from the other and from any other fault. A full volume itself is shown on
/// a real one (<see cref="LocalStoreFullTests"/>).
/// </remarks>
[TestClass]
public sealed class LocalStoreQuotaTests
{
    private const string Root = "/srv/vault";

    private static readonly ObjectKey Key = ObjectKey.Parse("blobs/data/abcd/over");

    /// <summary>The platform's code for a write a volume has no room for: ENOSPC, or Windows' disk-full error.</summary>
    private static int NoRoomCode => OperatingSystem.IsWindows() ? 112 : 28;

    /// <summary>The platform's code for a fault that is neither: EIO, or Windows' data error.</summary>
    private static int OtherFaultCode => OperatingSystem.IsWindows() ? 23 : 5;

    [TestMethod]
    public void TheCodeReadAsAQuota_IsTheOneThisPlatformNamesAQuota() =>
        Assert.Contains(
            "quota", Marshal.GetPInvokeErrorMessage(LocalFileSystemObjectStore.QuotaErrorCode), StringComparison.OrdinalIgnoreCase);

    [TestMethod]
    public void TheCodeReadAsNoRoom_IsTheOneThisPlatformNamesNoSpace() =>
        Assert.Contains("space", Marshal.GetPInvokeErrorMessage(NoRoomCode), StringComparison.OrdinalIgnoreCase);

    [TestMethod]
    public void APutTheQuotaRefuses_IsQuotaExceeded_NamingTheObjectAndTheVolume_InThePlatformsWords()
    {
        var answer = AsRaised(LocalFileSystemObjectStore.QuotaErrorCode);

        var refusal = LocalFileSystemObjectStore.RefusalOf(answer, Key, Root);

        Assert.IsInstanceOfType<StoreQuotaExceededException>(refusal, out var quota);
        Assert.Contains("blobs/data/abcd/over", quota.Message, StringComparison.Ordinal);
        Assert.Contains(Root, quota.Message, StringComparison.Ordinal);
        Assert.Contains(answer.Message, quota.Message, StringComparison.Ordinal);
        Assert.AreSame(answer, quota.InnerException);
    }

    [TestMethod]
    public void APutTheVolumeHasNoRoomFor_IsStillStoreFull_AndNotAQuota()
    {
        var refusal = LocalFileSystemObjectStore.RefusalOf(AsRaised(NoRoomCode), Key, Root);

        Assert.IsInstanceOfType<StoreFullException>(refusal, out var full);
        Assert.Contains("blobs/data/abcd/over", full.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void AnyOtherFault_IsNeither() =>
        Assert.IsNull(LocalFileSystemObjectStore.RefusalOf(AsRaised(OtherFaultCode), Key, Root));

    /// <summary>
    /// An answer as .NET raises one for <paramref name="code"/>: carrying the
    /// errno itself on Linux and macOS, and on Windows the HRESULT made of
    /// the error.
    /// </summary>
    private static IOException AsRaised(int code) =>
        new(Marshal.GetPInvokeErrorMessage(code), OperatingSystem.IsWindows() ? unchecked((int)0x80070000) | code : code);
}
