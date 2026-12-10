namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// What every store of the VSS mechanism's records does (ADR-0072
/// Amendment 10; FR-SNP-017): nothing recorded reads as no record; a record
/// written reads back by the keeper's name; writing a name again replaces its
/// record; removing a name removes its record and no other, and removing one
/// not recorded does nothing. Each store passes it unchanged: the one in
/// memory the mechanism's own tests use, on every platform, and the
/// registry's, on Windows, elevated, in a key of the test's own.
/// </summary>
public abstract class ShadowCopyRecordsContract
{
    private const string Left = "fallbackplan-20261210T000000Z-0badf00d";
    private const string Other = "fallbackplan-20261210T000001Z-0000aaaa";

    private protected abstract IShadowCopyRecords Records { get; }

    [TestMethod]
    public void NothingRecorded_ReadsAsNoRecord()
    {
        Assert.IsEmpty(Records.Read());
    }

    [TestMethod]
    public void ARecordWritten_ReadsBack_ByTheKeepersName()
    {
        var snapshot = Guid.NewGuid();

        Records.Write(Left, snapshot);

        var record = Assert.ContainsSingle(Records.Read());
        Assert.AreEqual(Left, record.Key);
        Assert.AreEqual(snapshot, record.Value);
    }

    [TestMethod]
    public void WritingANameAgain_ReplacesItsRecord()
    {
        var replaced = Guid.NewGuid();
        Records.Write(Left, Guid.NewGuid());

        Records.Write(Left, replaced);

        Assert.AreEqual(replaced, Assert.ContainsSingle(Records.Read()).Value);
    }

    [TestMethod]
    public void RemovingAName_RemovesItsRecord_AndNoOther()
    {
        var other = Guid.NewGuid();
        Records.Write(Left, Guid.NewGuid());
        Records.Write(Other, other);

        Records.Remove(Left);

        var record = Assert.ContainsSingle(Records.Read());
        Assert.AreEqual(Other, record.Key);
        Assert.AreEqual(other, record.Value);
    }

    [TestMethod]
    public void RemovingANameNotRecorded_DoesNothing()
    {
        Records.Remove(Left);
        Records.Write(Other, Guid.NewGuid());

        Records.Remove(Left);

        Assert.AreEqual(Other, Assert.ContainsSingle(Records.Read()).Key);
    }
}
