namespace FallbackPlan.Application.Tests;

/// <summary>
/// What is wrong with a byte rate, a byte size or a processor share a person
/// typed is one whole sentence for each way it can be wrong, naming what they
/// typed (NFR-UX-002, ADR-0031 Amendment 22): a form none of them reads, a
/// decimal unit where a binary one is asked for, too large a figure, or a
/// limit so small it would be a stop.
/// </summary>
/// <remarks>
/// The units a person types stay in the sentence as they are typed, and what
/// they typed stands in a hole. Which figures each accepts is held by
/// <see cref="ByteRateTests"/>, <see cref="CpuShareTests"/> and
/// <see cref="WriteBehindRoomSettingTests"/>.
/// </remarks>
[TestClass]
public sealed class MeasureDefectTests
{
    [TestMethod]
    [DataRow("fast", "'fast': a background limit is a whole number and a unit per second — B/s, KiB/s, MiB/s or GiB/s, as in '2 MiB/s'.")]
    [DataRow("10 MB/s", "'10 MB/s': write a binary unit — KiB/s, MiB/s or GiB/s. A decimal one is refused rather than guessed, because the two readings of the same text differ by up to seven percent.")]
    [DataRow("99999999999 GiB/s", "'99999999999 GiB/s': too large a rate to represent — leave the setting out for no limit.")]
    [DataRow("512 B/s", "'512 B/s': a background limit is at least 1 KiB/s. Anything slower is a stop rather than a limit; leave the setting out for no limit.")]
    public void AByteRate_ThatCannotBeRead_SaysWhyInOneSentence(string text, string defect)
    {
        Assert.IsFalse(ByteRate.TryParse(text, out _, out var said));
        Assert.AreEqual(defect, said);
    }

    [TestMethod]
    [DataRow("big", "'big': a size is a whole number and a unit — B, KiB, MiB, GiB or TiB, as in '2 GiB'.")]
    [DataRow("2 GB", "'2 GB': write a binary unit — KiB, MiB, GiB or TiB. A decimal one is refused rather than guessed, because the two readings of the same text differ by up to ten percent.")]
    [DataRow("99999999999 TiB", "'99999999999 TiB': too large a size to represent.")]
    public void AByteSize_ThatCannotBeRead_SaysWhyInOneSentence(string text, string defect)
    {
        Assert.IsFalse(ByteSize.TryParse(text, out _, out var said));
        Assert.AreEqual(defect, said);
    }

    [TestMethod]
    [DataRow("lots", "'lots': a background CPU limit is a whole percentage of this machine's processors, 1% to 99%, as in '25%'.")]
    [DataRow("100%", "'100%': a share of the whole machine or more limits nothing — leave the setting out for no limit.")]
    [DataRow("0%", "'0%': a background CPU limit is at least 1%. None at all is a stop rather than a limit; leave the setting out for no limit.")]
    public void AProcessorShare_ThatCannotBeRead_SaysWhyInOneSentence(string text, string defect)
    {
        Assert.IsFalse(CpuShare.TryParse(text, out _, out var said));
        Assert.AreEqual(defect, said);
    }
}
