using System.Globalization;
using FallbackPlan.Domain.Jobs;

namespace FallbackPlan.Application.Tests;

/// <summary>
/// A job's detail keeps the language it was said in (NFR-UX-002, ADR-0238
/// Amendment 3). A run says its detail in the service's culture, its lane
/// having started with the service; a request that cancels or settles a run
/// says why in the request's language; and a service that settles a run left
/// unfinished says why in its own. A page reading the row in another language
/// marks the detail with the language it is in, so the journal keeps that
/// beside the words.
/// </summary>
[TestClass]
public sealed class JobDetailLanguageTests
{
    private string _directory = null!;

    [TestInitialize]
    public void Initialize() =>
        _directory = Directory.CreateTempSubdirectory("fp-job-language-").FullName;

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_directory, recursive: true);

    [TestMethod]
    public void Transition_KeepsTheLanguageItsDetailIsSaidIn()
    {
        var jobs = JobStateStore.Open(_directory);
        var pseudo = jobs.Begin("set-1", 1_000);
        var english = jobs.Begin("set-2", 1_000);
        var none = jobs.Begin("set-3", 1_000);

        InCulture("qps-ploc", () => jobs.Transition(pseudo.Id, JobState.FailedPermanent, 2_000, "⟦Ţĥé ķéý ŵàš ŕéƒûšéð.⟧"));
        InCulture("en-AU", () => jobs.Transition(english.Id, JobState.FailedPermanent, 2_000, "The key was refused."));
        InCulture("de-DE", () => jobs.Transition(none.Id, JobState.FailedPermanent, 2_000, "The key was refused."));

        var kept = JobStateStore.Open(_directory).Jobs;
        Assert.AreEqual("qps-ploc", kept.Single(job => job.Id == pseudo.Id).DetailLanguage, ignoreCase: true, CultureInfo.InvariantCulture);
        Assert.AreEqual("en", kept.Single(job => job.Id == english.Id).DetailLanguage);
        Assert.AreEqual("en", kept.Single(job => job.Id == none.Id).DetailLanguage);
    }

    [TestMethod]
    public void ATransitionSayingNothing_KeepsTheDetailAndItsLanguage_AndOneSayingAgainKeepsTheNew()
    {
        var jobs = JobStateStore.Open(_directory);
        var job = jobs.Begin("set-1", 1_000);
        Assert.IsNull(InCulture("qps-ploc", () => jobs.Transition(job.Id, JobState.Scanning, 1_500)).DetailLanguage);

        InCulture("qps-ploc", () => jobs.Transition(job.Id, JobState.Paused, 2_000, "⟦Šûšþéñðéð⟧"));
        var resumed = InCulture("en", () => jobs.Transition(job.Id, JobState.Publishing, 3_000));
        Assert.AreEqual("⟦Šûšþéñðéð⟧", resumed.Detail);
        Assert.AreEqual("qps-ploc", resumed.DetailLanguage, ignoreCase: true, CultureInfo.InvariantCulture);

        // Words that read alike in both still say which language said them last.
        var said = InCulture("en", () => jobs.Transition(job.Id, JobState.Complete, 4_000, "⟦Šûšþéñðéð⟧"));
        Assert.AreEqual("en", said.DetailLanguage);
        Assert.AreEqual("en", Assert.ContainsSingle(JobStateStore.Open(_directory).Jobs).DetailLanguage);
    }

    [TestMethod]
    public void SettlingUnfinishedRows_KeepsTheLanguageTheirReasonIsSaidIn()
    {
        var jobs = JobStateStore.Open(_directory);
        jobs.Begin("set-1", 1_000);

        var settled = InCulture("qps-ploc", () => jobs.SettleUnfinished(2_000, "⟦Ţĥé šéŕvîçé šţöþþéð.⟧"));

        Assert.AreEqual("qps-ploc", Assert.ContainsSingle(settled).DetailLanguage, ignoreCase: true, CultureInfo.InvariantCulture);
        Assert.AreEqual(
            "qps-ploc", Assert.ContainsSingle(JobStateStore.Open(_directory).Jobs).DetailLanguage,
            ignoreCase: true, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public void ARowKeptBeforeLanguagesWere_SaysNone_AndALanguageSurvivesARestart()
    {
        File.WriteAllText(
            Path.Combine(_directory, "jobs.json"),
            """
            [{"id":"0a1b","backup_set_id":"set-1","state":"FailedPermanent","started_at":1000,"updated_at":2000,
              "snapshot_id":null,"detail":"The key was refused.","stats":null}]
            """);
        var jobs = JobStateStore.Open(_directory);
        Assert.IsNull(Assert.ContainsSingle(jobs.Jobs).DetailLanguage);

        var later = jobs.Begin("set-2", 3_000);
        InCulture("qps-ploc", () => jobs.Transition(later.Id, JobState.Skipped, 4_000, "⟦Ñö ðéšţîñàţîöñ⟧"));

        var reopened = JobStateStore.Open(_directory).Jobs;
        Assert.IsNull(reopened.Single(job => job.Id == "0a1b").DetailLanguage);
        Assert.AreEqual("qps-ploc", reopened.Single(job => job.Id == later.Id).DetailLanguage, ignoreCase: true, CultureInfo.InvariantCulture);
        Assert.DoesNotContain(
            "\"detail_language\":null",
            File.ReadAllText(Path.Combine(_directory, "jobs.json")).Replace(" ", "", StringComparison.Ordinal),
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
