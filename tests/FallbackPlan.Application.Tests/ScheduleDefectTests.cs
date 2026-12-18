namespace FallbackPlan.Application.Tests;

/// <summary>
/// What is wrong with a schedule a person typed is one whole sentence for
/// each way it can be wrong, naming what they typed (NFR-UX-002, ADR-0031
/// Amendment 20): a count that is not positive, a unit the grammar does not
/// know, a time of day that is not one, or neither form at all.
/// </summary>
/// <remarks>
/// The grammar's own forms, "every &lt;n&gt;&lt;unit&gt;" and "daily at HH:mm",
/// stay quoted in the sentence as a person types them, and what they typed
/// stands in a hole.
/// </remarks>
[TestClass]
public sealed class ScheduleDefectTests
{
    [TestMethod]
    [DataRow("every 0h", "'every 0h': expected 'every <n><unit>' with a positive number.")]
    [DataRow("every h", "'every h': expected 'every <n><unit>' with a positive number.")]
    [DataRow("every 5x", "'every 5x': unit must be m, h, or d.")]
    [DataRow("daily at 25:00", "'daily at 25:00': expected 'daily at HH:mm' (24-hour).")]
    [DataRow("weekly", "'weekly': a schedule is 'every <n><unit>' or 'daily at HH:mm'.")]
    public void ASchedule_ThatCannotBeRead_SaysWhyInOneSentence(string text, string defect)
    {
        Assert.IsFalse(Schedule.TryParse(text, out var schedule, out var said));
        Assert.IsNull(schedule);
        Assert.AreEqual(defect, said);
    }

    [TestMethod]
    public void AScheduleThatCanBeRead_HasNoDefect()
    {
        Assert.IsTrue(Schedule.TryParse("daily at 02:30", out var schedule, out var said));
        Assert.IsNotNull(schedule);
        Assert.IsNull(said);
    }
}
