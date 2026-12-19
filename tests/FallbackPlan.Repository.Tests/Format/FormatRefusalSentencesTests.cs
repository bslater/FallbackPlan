using FallbackPlan.Repository.Format.Cbor;
using FallbackPlan.Repository.Format.Compression;
using FallbackPlan.Repository.Format.Records;
using FallbackPlan.Repository.Packing;

namespace FallbackPlan.Repository.Tests.Format;

/// <summary>
/// Each format refusal that names no violation of its own says which rules
/// the bytes broke in one whole sentence (NFR-UX-002, ADR-0031 Amendment 48).
/// </summary>
/// <remarks>
/// Each was a literal of its project's, passed to the base exception by the
/// constructor that takes no message. Each is now a resource of that
/// project's own. Why a winning index entry is reported damaged is read whole
/// by <see cref="Index.IndexPrecedenceTests"/> and
/// <see cref="Catalogue.CatalogueReachTests"/>.
/// </remarks>
[TestClass]
public sealed class FormatRefusalSentencesTests
{
    [TestMethod]
    public void EachRefusalWithNoMessageOfItsOwn_NamesTheRulesBroken()
    {
        Assert.AreEqual("CBOR input violates the deterministic encoding profile.", new CborFormatException().Message);
        Assert.AreEqual("Stored bytes violate the compression rules of specification 10.", new CompressionFormatException().Message);
        Assert.AreEqual("Record bytes violate the framing rules of specification 04.", new RecordFormatException().Message);
        Assert.AreEqual("Blob bytes violate the container rules of specification 05.", new BlobFormatException().Message);
    }
}
