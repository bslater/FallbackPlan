using System.Globalization;
using FallbackPlan.Domain.Configuration;

namespace FallbackPlan.Application.Tests;

/// <summary>
/// What a destination's ledger keeps of its last sync and its last drill
/// keeps the language it was said in (NFR-UX-002, ADR-0238 Amendment 7). A
/// pass says why it failed, and a drill why it failed or what it could not
/// prove, in the culture it runs under. A destination's row in a set's status
/// shows the ledger's words where they stand, and otherwise a reason the
/// service says as the status is read, in the request's language. A page
/// reading the row in another language marks either with the language it is
/// in, so the ledger keeps that beside the words, and the row says it.
/// </summary>
[TestClass]
public sealed class DestinationWordsLanguageTests
{
    private const string SetId = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    private const string Pseudo = "⟦Ţĥé ķéý ŵàš ŕéƒûšéð.⟧";

    private static readonly IReadOnlyList<string> SetRoot = ["/home/someone/documents"];

    private string _state = null!;

    [TestInitialize]
    public void Initialize() =>
        _state = Directory.CreateTempSubdirectory("fp-ledger-language-").FullName;

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_state, recursive: true);

    [TestMethod]
    public void WhyASyncDidNotSucceed_KeepsTheLanguageItIsSaidIn_AndASuccessClearsItWithTheWords()
    {
        var ledger = DestinationSyncStore.Open(_state);

        InCulture("qps-ploc", () => ledger.RecordFailure(SetId, "failed", DestinationSyncState.Failed, Pseudo, 1_000));
        InCulture("en-AU", () => ledger.RecordBehind(SetId, "behind", "The peer is busy.", 1_000));
        InCulture("de-DE", () => ledger.RecordHeldForDamage(SetId, "held", "Two blobs are damaged.", 1_000));

        var kept = DestinationSyncStore.Open(_state);
        Assert.AreEqual("qps-ploc", kept.Find(SetId, "failed")!.LastErrorLanguage, ignoreCase: true, CultureInfo.InvariantCulture);
        Assert.AreEqual("en", kept.Find(SetId, "behind")!.LastErrorLanguage);
        Assert.AreEqual("en", kept.Find(SetId, "held")!.LastErrorLanguage, "a culture the build has no words for is said in English");

        // A success clears the words, and their language with them.
        var cleared = InCulture("qps-ploc", () => ledger.RecordSuccess(SetId, "failed", objects: 1, 2_000, syncedSequence: 1));
        Assert.IsNull(cleared.LastError);
        Assert.IsNull(cleared.LastErrorLanguage);
    }

    [TestMethod]
    public void ASuccessHeldByDamage_SaysWhyInTheLanguageItRunsUnder()
    {
        var ledger = DestinationSyncStore.Open(_state);
        ledger.RecordDamage(SetId, "vault", ["blobs/data/aa"], [], 1_000);

        var held = InCulture("qps-ploc", () => ledger.RecordSuccess(SetId, "vault", objects: 1, 2_000, syncedSequence: 1));

        Assert.IsNotNull(held.LastError, "damage outlives the copy that succeeds around it");
        Assert.AreEqual("qps-ploc", held.LastErrorLanguage, ignoreCase: true, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public void ADrill_KeepsTheLanguageItsFailureOrItsLimitIsSaidIn_AndOneThatSaysNothingKeepsNone()
    {
        var ledger = DestinationSyncStore.Open(_state);

        var failed = InCulture("qps-ploc", () => ledger.RecordDrill(SetId, "failed", 0, 0, Pseudo, limit: null, 1_000));
        var limited = InCulture("en-GB", () => ledger.RecordDrill(SetId, "limited", 3, 30, failure: null, "⟦çöñţéñţ⟧", 1_000));
        var incomplete = InCulture("qps-ploc", () => ledger.RecordIncompleteDrill(SetId, "incomplete", Pseudo, 1_000));
        Assert.AreEqual("qps-ploc", failed.DrillLanguage, ignoreCase: true, CultureInfo.InvariantCulture);
        Assert.AreEqual("en", limited.DrillLanguage);
        Assert.AreEqual("qps-ploc", incomplete.DrillLanguage, ignoreCase: true, CultureInfo.InvariantCulture);

        // A drill that proved everything says nothing, so its words' language
        // goes with the words it replaced.
        var passed = InCulture("qps-ploc", () => ledger.RecordDrill(SetId, "failed", 3, 30, failure: null, limit: null, 2_000));
        Assert.IsNull(passed.DrillFailure);
        Assert.IsNull(passed.DrillLanguage);
        Assert.AreEqual("en", DestinationSyncStore.Open(_state).Find(SetId, "limited")!.DrillLanguage);
    }

    [TestMethod]
    public void WhatSaysNothing_KeepsTheWordsAndTheirLanguage_AndASyncAndADrillKeepEachOthers()
    {
        var ledger = DestinationSyncStore.Open(_state);
        InCulture("qps-ploc", () => ledger.RecordFailure(SetId, "vault", DestinationSyncState.Unavailable, Pseudo, 1_000));
        InCulture("en", () => ledger.RecordDrill(SetId, "vault", 0, 0, "The replica would not open.", limit: null, 1_500));

        // A verification and a sweep say nothing of the copy's failure, and a
        // failing sync says nothing of the drill.
        InCulture("en", () => ledger.RecordVerification(SetId, "vault", objects: 1, population: 1, verifiedSequence: 1, sampleCursor: null, 2_000));
        var again = InCulture("en", () => ledger.RecordFailure(SetId, "vault", DestinationSyncState.Failed, "The peer refused.", 3_000));

        Assert.AreEqual("en", again.LastErrorLanguage);
        Assert.AreEqual("en", again.DrillLanguage);
        var drilled = InCulture("qps-ploc", () => ledger.RecordDrill(SetId, "vault", 0, 0, Pseudo, limit: null, 4_000));
        Assert.AreEqual("en", drilled.LastErrorLanguage);
        Assert.AreEqual("qps-ploc", drilled.DrillLanguage, ignoreCase: true, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public void ARowKeptBeforeLanguagesWere_SaysNone_NoneIsWrittenForIt_AndALanguageSurvivesARestart()
    {
        File.WriteAllText(
            Path.Combine(_state, "destinations.json"),
            $$"""
            { "schema_version": 17, "destinations": [
                { "set": "{{SetId}}", "destination": "vault", "state": "Failed", "last_attempt_at": 1000,
                  "last_error": "The peer refused.", "drilled_at": 900, "drill_failure": "The replica would not open." } ] }
            """);

        var ledger = DestinationSyncStore.Open(_state);
        var old = ledger.Find(SetId, "vault")!;
        Assert.AreEqual("The peer refused.", old.LastError, "a schema-17 ledger must migrate, not quarantine");
        Assert.IsNull(old.LastErrorLanguage);
        Assert.IsNull(old.DrillLanguage);

        InCulture("qps-ploc", () => ledger.RecordFailure(SetId, "other", DestinationSyncState.Failed, Pseudo, 2_000));

        var reopened = DestinationSyncStore.Open(_state);
        Assert.IsNull(reopened.Find(SetId, "vault")!.LastErrorLanguage);
        Assert.AreEqual("qps-ploc", reopened.Find(SetId, "other")!.LastErrorLanguage, ignoreCase: true, CultureInfo.InvariantCulture);
        var text = File.ReadAllText(Path.Combine(_state, "destinations.json"));
        Assert.Contains("\"schema_version\": 18", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"last_error_language\": null", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"drill_language\": null", text, StringComparison.Ordinal);
    }

    [TestMethod]
    public void ARowsDetail_IsInTheLanguageTheLedgerKept_WhereItsWordsStand()
    {
        var record = Row(DestinationSyncState.Failed) with { LastError = Pseudo, LastErrorLanguage = "qps-ploc" };
        var older = Row(DestinationSyncState.Failed) with { LastError = "The peer refused." };

        var input = InCulture("en", () => Describe(record));
        var unknown = InCulture("en", () => Describe(older));

        Assert.AreEqual(Pseudo, input.Detail);
        Assert.AreEqual("qps-ploc", input.DetailLanguage);
        Assert.AreEqual("The peer refused.", unknown.Detail);
        Assert.IsNull(unknown.DetailLanguage, "a row kept before rows said a language names none");

        // An owed seed's reason gives way to the ledger's own words, and to their language.
        var owed = InCulture("en", () => Describe(Row(DestinationSyncState.InSync) with
        {
            NeedsFull = true, LastError = Pseudo, LastErrorLanguage = "qps-ploc",
        }));
        Assert.AreEqual(SyncCause.AwaitingSeed, owed.Cause);
        Assert.AreEqual("qps-ploc", owed.DetailLanguage);
    }

    [TestMethod]
    public void ARowsDetail_SaidAsTheStatusIsRead_IsInTheLanguageItIsSaidInThen()
    {
        var kept = Row(DestinationSyncState.InSync, lastSuccessAt: 1_000) with { LastErrorLanguage = "en" };

        var catchingUp = InCulture("qps-ploc", () => Describe(kept, lastCompletedAt: 5_000));
        var neverSynced = InCulture("qps-ploc", () => Describe(null));
        var awaitingFirst = InCulture("qps-ploc", () => Describe(
            Row(DestinationSyncState.Behind) with { LastError = "The peer is busy.", LastErrorLanguage = "en" }, hasSnapshot: false));
        var owedSeed = InCulture("qps-ploc", () => Describe(Row(DestinationSyncState.InSync) with { NeedsFull = true }));
        var undeclared = InCulture("qps-ploc", () => DestinationStatus.Describe(
            "gone", declared: null, SetRoot, record: null, 0, 10_000, _ => 7UL, hasSnapshot: true));
        var healthy = InCulture("qps-ploc", () => Describe(Row(DestinationSyncState.InSync, lastSuccessAt: 9_000)));

        Assert.AreEqual(SyncCause.CatchingUp, catchingUp.Cause);
        foreach (var said in new[] { catchingUp, neverSynced, awaitingFirst, owedSeed, undeclared })
        {
            Assert.IsNotNull(said.Detail, said.Cause.ToString());
            Assert.AreEqual("qps-ploc", said.DetailLanguage, ignoreCase: true, CultureInfo.InvariantCulture, said.Cause.ToString());
        }

        Assert.IsNull(healthy.Detail);
        Assert.IsNull(healthy.DetailLanguage, "a row that says nothing is in no language");
    }

    private static DestinationSyncRecord Row(DestinationSyncState state, ulong? lastSuccessAt = null) => new()
    {
        SetId = SetId,
        Destination = "vault",
        State = state,
        LastAttemptAt = 1_000,
        LastSuccessAt = lastSuccessAt,
    };

    private static DestinationStatusInput Describe(
        DestinationSyncRecord? record, ulong lastCompletedAt = 0, bool hasSnapshot = true) =>
        DestinationStatus.Describe(
            "vault",
            new DestinationConfiguration
            {
                Id = new string('1', 32), Name = "vault", Kind = DestinationKind.LocalPath, Path = "/mnt/vault",
            },
            SetRoot, record, lastCompletedAt, 10_000, path => (ulong)path.Length, hasSnapshot);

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
