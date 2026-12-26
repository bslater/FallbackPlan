using System.Globalization;
using FallbackPlan.Application;

namespace FallbackPlan.Application.Tests;

/// <summary>
/// Notices are the channel that survives being ignored, which is exactly why
/// they must not accumulate: one that outlives its cause, or one that shows a
/// figure from last week, teaches an operator to stop reading them. A notice
/// that found something about a backup's files says it in counts and keeps the
/// names beside it, for a caller who unlocks the set (FR-WOR-007). Each
/// notice keeps the language its message was said in, for a reader in another
/// (NFR-UX-002, ADR-0238 Amendment 2).
/// </summary>
[TestClass]
public sealed class NoticeStoreTests
{
    private string _state = null!;

    [TestInitialize]
    public void SetUp()
    {
        _state = Path.Combine(Path.GetTempPath(), $"fbp-notices-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_state);
    }

    [TestCleanup]
    public void TearDown()
    {
        try
        {
            Directory.Delete(_state, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A test directory that will not delete is not a test failure.
        }
    }

    [TestMethod]
    public void Raise_TheSameKeyTwice_KeepsOneNoticeAndShowsTheLatestMessage()
    {
        // The figures in a notice move — bytes short, objects unproven. The
        // store used to return the existing notice untouched, so the first
        // observation was displayed forever while reality drifted away from it.
        var store = NoticeStore.Open(_state);

        var first = store.Raise("quota-low:friend", "3 GiB short", 1_000);
        var second = store.Raise("quota-low:friend", "9 GiB short", 5_000);

        Assert.AreEqual(first.Id, second.Id, "one condition is one notice, not a pile");
        Assert.AreEqual("9 GiB short", second.Message);
        Assert.AreEqual(1_000UL, second.RaisedAt, "the first sighting is the useful timestamp — since when");
        Assert.HasCount(1, store.Unacknowledged);
        Assert.AreEqual("9 GiB short", NoticeStore.Open(_state).Unacknowledged.Single().Message);
    }

    [TestMethod]
    public void Raise_WithNames_KeepsThemBesideTheMessage_AndOnRecordAcrossAReopen()
    {
        // FR-WOR-007 as amended (ADR-0089 Amendment 1): a notice says what it
        // found in counts, and the file names it leaves out are kept beside
        // it, with the set they belong to, for a caller who unlocks that set.
        var store = NoticeStore.Open(_state);

        var raised = store.Raise(
            "drill-failed:set-1:vault", "a sampled file would not restore", 1_000,
            new NoticeNames("set-1", ["docs/report.txt"]));

        Assert.AreEqual("set-1", raised.SetId);
        Assert.AreEqual("docs/report.txt", Assert.ContainsSingle(raised.Names!));
        Assert.DoesNotContain("report.txt", raised.Message, StringComparison.Ordinal);

        var reopened = Assert.ContainsSingle(NoticeStore.Open(_state).Unacknowledged);
        Assert.AreEqual("set-1", reopened.SetId);
        Assert.AreEqual("docs/report.txt", Assert.ContainsSingle(reopened.Names!));
    }

    [TestMethod]
    public void Raise_AgainUnderTheSameKey_ReplacesTheNamesWithTheNewFindings()
    {
        var store = NoticeStore.Open(_state);
        store.Raise("drill-failed:set-1:vault", "first", 1_000, new NoticeNames("set-1", ["docs/a.txt"]));

        var refreshed = store.Raise("drill-failed:set-1:vault", "second", 2_000, new NoticeNames("set-1", ["docs/b.txt"]));

        Assert.AreEqual("docs/b.txt", Assert.ContainsSingle(refreshed.Names!));
        Assert.AreEqual(
            "docs/b.txt", Assert.ContainsSingle(Assert.ContainsSingle(NoticeStore.Open(_state).Unacknowledged).Names!));
    }

    [TestMethod]
    public void Raise_WithoutNames_WritesTheLedgerAsBefore()
    {
        // An older service reads the ledger this one writes: a notice that
        // names no files carries neither field, so its record is unchanged.
        var store = NoticeStore.Open(_state);

        var raised = store.Raise("quota-low:friend", "3 GiB short", 1_000);

        Assert.IsNull(raised.SetId);
        Assert.IsNull(raised.Names);
        var written = File.ReadAllText(Path.Combine(_state, "notices.json"));
        Assert.DoesNotContain("\"names\"", written, StringComparison.Ordinal);
        Assert.DoesNotContain("\"set_id\"", written, StringComparison.Ordinal);
    }

    [TestMethod]
    public void Resolve_AConditionThatCleared_StopsItSurfacingWithoutAHuman()
    {
        // The drive is plugged back in. Nobody should have to dismiss a warning
        // about a problem that no longer exists.
        var store = NoticeStore.Open(_state);
        store.Raise("destination-unavailable:vault", "the drive is unplugged", 1_000);

        Assert.IsTrue(store.Resolve("destination-unavailable:vault", 2_000));

        Assert.IsEmpty(store.Unacknowledged);
        Assert.IsEmpty(NoticeStore.Open(_state).Unacknowledged);

        // On record, not erased: what was once wrong stays visible in history.
        Assert.AreEqual(2_000UL, store.Notices.Single().AcknowledgedAt);
    }

    [TestMethod]
    public void Resolve_NothingOutstanding_SaysSoRatherThanInventingANotice()
    {
        var store = NoticeStore.Open(_state);

        Assert.IsFalse(store.Resolve("destination-unavailable:vault", 2_000));
        Assert.IsEmpty(store.Notices);
    }

    [TestMethod]
    public void Resolve_ThenTheConditionReturns_RaisesAFreshNotice()
    {
        // A recurrence is news again — it must not be swallowed by the
        // resolved one sharing its key.
        var store = NoticeStore.Open(_state);
        var first = store.Raise("destination-unavailable:vault", "the drive is unplugged", 1_000);
        store.Resolve("destination-unavailable:vault", 2_000);

        var second = store.Raise("destination-unavailable:vault", "the drive is unplugged again", 3_000);

        Assert.AreNotEqual(first.Id, second.Id);
        Assert.AreEqual(3_000UL, second.RaisedAt);
        Assert.HasCount(1, store.Unacknowledged);
    }

    [TestMethod]
    public void RaiseUnlessAcknowledged_AFindingAPersonAcknowledged_IsNotRaisedAgainWhileUnchanged()
    {
        // A finding that stays true for good, such as snapshots a wrong clock
        // misdated, is looked at once. Asking again on every pass, saying the
        // same thing, is how a person learns to stop reading.
        var store = NoticeStore.Open(_state);
        var raised = store.RaiseUnlessAcknowledged("capture-time-implausible:docs", "snapshot 5a5a is out of step", 1_000);
        Assert.IsNotNull(raised);
        Assert.IsTrue(store.Acknowledge(raised.Id, 2_000));

        Assert.IsNull(store.RaiseUnlessAcknowledged("capture-time-implausible:docs", "snapshot 5a5a is out of step", 3_000));
        Assert.IsEmpty(store.Unacknowledged);
        Assert.IsEmpty(NoticeStore.Open(_state).Unacknowledged);
    }

    [TestMethod]
    public void RaiseUnlessAcknowledged_AFindingThatChanged_IsNewsAgain()
    {
        var store = NoticeStore.Open(_state);
        var first = store.RaiseUnlessAcknowledged("capture-time-implausible:docs", "snapshot 5a5a is out of step", 1_000)!;
        store.Acknowledge(first.Id, 2_000);

        var second = store.RaiseUnlessAcknowledged(
            "capture-time-implausible:docs", "snapshots 5a5a and 6b6b are out of step", 3_000);

        Assert.IsNotNull(second);
        Assert.AreNotEqual(first.Id, second.Id);
        Assert.AreEqual("snapshots 5a5a and 6b6b are out of step", Assert.ContainsSingle(store.Unacknowledged).Message);
    }

    [TestMethod]
    public void RaiseUnlessAcknowledged_WhileUnacknowledged_RefreshesAsRaiseDoes()
    {
        var store = NoticeStore.Open(_state);
        var first = store.RaiseUnlessAcknowledged("capture-time-implausible:docs", "snapshot 5a5a is out of step", 1_000)!;

        var second = store.RaiseUnlessAcknowledged(
            "capture-time-implausible:docs", "snapshots 5a5a and 6b6b are out of step", 3_000)!;

        Assert.AreEqual(first.Id, second.Id, "one condition is one notice, not a pile");
        Assert.AreEqual(1_000UL, second.RaisedAt);
        Assert.AreEqual("snapshots 5a5a and 6b6b are out of step", Assert.ContainsSingle(store.Unacknowledged).Message);
    }

    [TestMethod]
    public void Raise_KeepsTheLanguageTheMessageIsSaidIn()
    {
        var store = NoticeStore.Open(_state);

        var pseudo = InCulture("qps-ploc", () => store.Raise("drill-failed:a", "⟦Ŝàmþļé⟧", 1_000));
        var english = InCulture("en-AU", () => store.Raise("drill-failed:b", "a sampled file would not restore", 1_000));
        var none = InCulture("de-DE", () => store.Raise("drill-failed:c", "a sampled file would not restore", 1_000));

        Assert.AreEqual("qps-ploc", pseudo.Language, ignoreCase: true, CultureInfo.InvariantCulture);
        Assert.AreEqual("en", english.Language);
        Assert.AreEqual("en", none.Language);
    }

    [TestMethod]
    public void Raise_AgainInAnotherLanguage_KeepsTheLanguageOfItsNewWords()
    {
        var store = NoticeStore.Open(_state);
        InCulture("en", () => store.Raise("peer-behind:p", "'vault' is behind.", 1_000));

        var said = InCulture("qps-ploc", () => store.Raise("peer-behind:p", "⟦'vault' ïš ƀéĥîñð.⟧", 2_000));
        Assert.AreEqual("qps-ploc", said.Language, ignoreCase: true, CultureInfo.InvariantCulture);

        // Words that read the same in both still say which language said them last.
        var same = InCulture("en", () => store.Raise("peer-behind:p", "⟦'vault' ïš ƀéĥîñð.⟧", 3_000));
        Assert.AreEqual("en", same.Language);
        Assert.AreEqual("en", Assert.ContainsSingle(NoticeStore.Open(_state).Notices).Language);
    }

    [TestMethod]
    public void ANoticeKeptBeforeLanguagesWere_SaysNone_AndALanguageSurvivesARestart()
    {
        File.WriteAllText(
            Path.Combine(_state, "notices.json"),
            """[{"id":"ab12cd34","key":"peer-behind:p","message":"'vault' is behind.","raised_at":1000,"acknowledged_at":null}]""");
        var store = NoticeStore.Open(_state);
        Assert.IsNull(Assert.ContainsSingle(store.Notices).Language);

        InCulture("qps-ploc", () => store.Raise("peer-behind:q", "⟦'office' ïš ƀéĥîñð.⟧", 2_000));
        var reopened = NoticeStore.Open(_state).Notices;
        Assert.IsNull(reopened.Single(notice => notice.Key == "peer-behind:p").Language);
        Assert.AreEqual("qps-ploc", reopened.Single(notice => notice.Key == "peer-behind:q").Language, ignoreCase: true, CultureInfo.InvariantCulture);
        Assert.DoesNotContain(
            "\"language\":null", File.ReadAllText(Path.Combine(_state, "notices.json")).Replace(" ", "", StringComparison.Ordinal),
            StringComparison.Ordinal);
    }

    private static T InCulture<T>(string name, Func<T> said)
    {
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(name);
        try
        {
            return said();
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
