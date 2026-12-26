namespace FallbackPlan.Web.Tests;

/// <summary>
/// The overview's destination cards, pinned structurally: a completion ring
/// per destination, read from the service's own figures (contract 1.24) and
/// never re-derived, with the uncounted case drawn as uncounted rather than
/// as empty; the deep sweep's row (contract 1.46), the console half of
/// FR-VER-003's report of a circuit, and none for a staging archive, whose
/// sweep contract 1.111 withdrew (ADR-0233 Amendment 14); the drill's row with its
/// drill-now button (contract 1.58), the console half of FR-DRL-003; and
/// the row saying what a cloud destination's store was asked (contract 1.69),
/// the console half of FR-DEST-019; and the badge and note saying nothing
/// restores from a store that archived the replica's metadata (contract
/// 1.70), the console half of FR-DEST-020.
/// </summary>
/// <remarks>
/// Like <see cref="ConsoleProgressScriptTests"/>: no browser, just the
/// script's own text, failing with the reason spelled out. The mistake these
/// exist to keep dead is the one the wire field <c>measured_at</c> was added
/// for — a destination no pass has reached holds an unknown amount, and a
/// ring drawn at zero over it tells the person their backup is not there.
/// </remarks>
[TestClass]
public sealed class ConsoleDestinationCardTests
{
    private static string AppJs()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "FallbackPlan.slnx")))
        {
            directory = directory.Parent!;
        }

        Assert.IsNotNull(directory, "the repository root (FallbackPlan.slnx) was not found above the test assembly");
        return File.ReadAllText(Path.Combine(
            directory.FullName, "src", "FallbackPlan.Web", "wwwroot", "app.js"));
    }

    private static string FunctionBody(string script, string name)
    {
        var start = script.IndexOf($"function {name}", StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, $"app.js no longer declares '{name}'");

        var end = script.IndexOf("\nfunction ", start + 1, StringComparison.Ordinal);
        var alt = script.IndexOf("\nconst ", start + 1, StringComparison.Ordinal);
        if (alt >= 0 && (end < 0 || alt < end))
        {
            end = alt;
        }

        return end < 0 ? script[start..] : script[start..end];
    }

    [TestMethod]
    public void Completion_AnUncountedDestination_IsNullRatherThanZero()
    {
        var body = FunctionBody(AppJs(), "destCompletion");

        Assert.Contains("measuredAt == null", body, StringComparison.Ordinal);
        Assert.Contains("return null", body, StringComparison.Ordinal);
        Assert.IsFalse(
            body.Contains("measuredAt == null) return 0", StringComparison.Ordinal),
            "an uncounted destination must not read as zero per cent — that claims it holds nothing");
    }

    [TestMethod]
    public void Completion_IsTheServicesFigures_NotAReDerivation()
    {
        var body = FunctionBody(AppJs(), "destCompletion");

        // The console renders the service's answer and never re-derives one
        // beside it (ADR-0028 §8). Held over owed is arithmetic on two wire
        // fields, which is the rendering; anything reaching for object counts
        // or the job feed here would be a second opinion.
        Assert.Contains("d.heldBytes / d.owedBytes", body, StringComparison.Ordinal);
        Assert.IsFalse(body.Contains("S.progress", StringComparison.Ordinal),
            "the standing completion figure must not be taken from the live job feed");
    }

    [TestMethod]
    public void Completion_ADestinationOwedNothing_IsComplete()
    {
        var body = FunctionBody(AppJs(), "destCompletion");

        // A counted destination that is owed nothing holds all of nothing.
        // Dividing by zero here would render NaN into the page.
        Assert.Contains("owedBytes > 0", body, StringComparison.Ordinal);
        Assert.Contains("return 100", body, StringComparison.Ordinal);
    }

    [TestMethod]
    public void Ring_WithNoFigure_DrawsTheTrackAloneAndNoArc()
    {
        var body = FunctionBody(AppJs(), "ring");

        Assert.Contains("unknown", body, StringComparison.Ordinal);
        Assert.Contains("ring-track", body, StringComparison.Ordinal);

        // The arc element itself is conditional: an unknown ring has no
        // ring-fill to offset, so it cannot be mistaken for a full circle
        // with a zero-length arc.
        Assert.Contains("known ?", body, StringComparison.Ordinal);
    }

    [TestMethod]
    public void Ring_TheArcLength_IsAppliedFromScriptNotAnInlineStyle()
    {
        var script = AppJs();

        // The page forbids inline style attributes, which is why the meters'
        // widths are applied in the render pass; the ring follows the same
        // route rather than inventing a second one.
        Assert.Contains("arc.style.strokeDashoffset", script, StringComparison.Ordinal);
        Assert.IsFalse(
            FunctionBody(script, "ring").Contains("style=", StringComparison.Ordinal),
            "the ring markup must carry no inline style attribute");
    }

    [TestMethod]
    public void Card_TheDeepSweep_HasARowOfItsOwn()
    {
        var body = FunctionBody(AppJs(), "renderSetCard");

        Assert.Contains("sweepLabel(d)", body, StringComparison.Ordinal);
        Assert.Contains("\"Dest_DeepVerify\"", body, StringComparison.Ordinal);
    }

    [TestMethod]
    public void SweepLabel_ARowWithNoSweep_DrawsNoLine()
    {
        var body = FunctionBody(AppJs(), "sweepLabel");

        // A kind nothing reads back in full, or a service older than 1.46.
        // "Never read back" there would claim a sweep that does not exist.
        Assert.Contains("d.deepSweep == null", body, StringComparison.Ordinal);
        Assert.Contains("return null", body, StringComparison.Ordinal);
    }

    [TestMethod]
    public void Card_WhatTheStoreWasAsked_HasARowOfItsOwn_AndNoneWhereNothingIsCounted()
    {
        var script = AppJs();
        Assert.Contains("requestsLabel(d)", FunctionBody(script, "renderSetCard"), StringComparison.Ordinal);

        // A local path, a peer, or a service older than 1.69: a row of zeros
        // there would say the store was asked nothing, which nobody counted.
        var body = FunctionBody(script, "requestsLabel");
        Assert.Contains("d.requests == null", body, StringComparison.Ordinal);
        Assert.Contains("return null", body, StringComparison.Ordinal);
        Assert.Contains("\"Requests_WindowSince\"", body, StringComparison.Ordinal);
    }

    [TestMethod]
    public void Card_AStoreThatArchivedTheReplicasMetadata_SaysSoOnItsSummary_AndNoneWhereNoneIsNamed()
    {
        var script = AppJs();
        var card = FunctionBody(script, "renderSetCard");
        Assert.Contains("archivedMetadataNote(d)", card, StringComparison.Ordinal);
        Assert.Contains("\"Dest_RestoresNothing\"", card, StringComparison.Ordinal);

        // The copy is in sync and its circle full: only the badge says that
        // no restore can open it, and only where the service named an object.
        var body = FunctionBody(script, "archivedMetadataNote");
        Assert.Contains("d.archivedMetadata == null", body, StringComparison.Ordinal);
        Assert.Contains("return null", body, StringComparison.Ordinal);
        Assert.Contains("blobs/data/", body, StringComparison.Ordinal);
    }

    [TestMethod]
    public void SweepLabel_OnlyWhenAsked_IsNotNever()
    {
        var body = FunctionBody(AppJs(), "sweepLabel");

        // A peer whose operator stated no cadence is read in full only when a
        // person asks (FR-VER-008). Drawn as "never", it would look overdue.
        Assert.Contains("intervalDays == null", body, StringComparison.Ordinal);
        Assert.Contains("verify-destination", body, StringComparison.Ordinal);
    }

    [TestMethod]
    public void SweepLabel_AStall_IsSaidWhateverClosedBefore_AndTheCloseIsTheClaim()
    {
        var body = FunctionBody(AppJs(), "sweepLabel");

        Assert.Contains("stalls > 0", body, StringComparison.Ordinal);

        // Only a closed circuit supports "every stored object was read back";
        // the count read in the circuit under way is progress, never that.
        Assert.Contains("circuitClosedAt", body, StringComparison.Ordinal);
        Assert.Contains("readThisCircuit", body, StringComparison.Ordinal);
        Assert.IsTrue(
            body.IndexOf("stalls > 0", StringComparison.Ordinal) < body.IndexOf("circuitClosedAt != null", StringComparison.Ordinal),
            "the stall is checked before the close, so a stuck circuit is never drawn as settled");
    }

    [TestMethod]
    public void SweepLabel_ACircuitThatPassedOverArchivedBlobs_SaysHowMany_RatherThanEveryObject()
    {
        var body = FunctionBody(AppJs(), "sweepLabel");

        // A circuit closes past what the store holds only in an archival tier
        // (ADR-0104), so its close supports "every stored object was read
        // back" only where it passed over none (ADR-0106).
        Assert.Contains("circuitArchived", body, StringComparison.Ordinal);
        Assert.Contains("\"Sweep_EveryStoredBut\"", body, StringComparison.Ordinal);
    }

    [TestMethod]
    public void Card_DrawsNoStagingArchiveSweep_EvenOneAnOlderServiceSends()
    {
        // Contract 1.111 withdrew it (ADR-0233 Amendment 14): no set has a
        // staging archive to sweep, so a line for one could only repeat what a
        // service from 1.63 to 1.110 said of a set that has since converted.
        var script = AppJs();

        Assert.DoesNotContain("stagingSweep", FunctionBody(script, "renderSetCard"), StringComparison.Ordinal);
        Assert.DoesNotContain("function stagingSweepLabel", script, StringComparison.Ordinal);
    }

    [TestMethod]
    public void Card_ARunsStoredFiles_CountOnlyWhereTheServiceSaysItWrites()
    {
        var script = AppJs();

        // A staging set's live job is a capture, not a transfer, and a peer
        // or a destination a direct-ship run left out gains nothing from the
        // run either. Crediting any of them with what the run stored would
        // claim work that has not started reaching it: whether the run
        // writes to a destination is the service's answer (contract 1.55).
        Assert.Contains("d.inRun ? stored", FunctionBody(script, "destHolding"), StringComparison.Ordinal);

        var card = FunctionBody(script, "renderSetCard");
        Assert.DoesNotContain("config?.directShip", card, StringComparison.Ordinal,
            "the set's configuration cannot say which destinations a run reached");
        Assert.Contains("destCompletion(d)", card, StringComparison.Ordinal,
            "the bytes a destination holds of its own keep-set are still shown, as detail");
    }

    [TestMethod]
    public void Drill_NeverDrilled_ReadsAsNeitherPassedNorFailed()
    {
        var body = FunctionBody(AppJs(), "drillLabel");

        // Three states, three answers (contract 1.25). "Never drilled" and
        // "could not restore" both mean this destination has not been shown
        // to work, and only the second means something is wrong — a label
        // that folded "never" into either would make an unexercised
        // destination look like an exercised one.
        Assert.Contains("drilledAt == null", body, StringComparison.Ordinal);
        Assert.Contains("\"Drill_Never\"", body, StringComparison.Ordinal);
        Assert.Contains("d.drillFailure", body, StringComparison.Ordinal);
        Assert.Contains("\"Drill_Failed\"", body, StringComparison.Ordinal);
    }

    [TestMethod]
    public void Drill_APassWithAStatedLimit_IsNeitherAFailureNorAPlainPass()
    {
        var body = FunctionBody(AppJs(), "drillLabel");

        // Contract 1.27: a write-only set's drill proves the road back as far
        // as the sealed content. The label says exactly that — not "restored",
        // which it did not do, and not "could not restore", which it did not
        // find — and the limit's own words go through the escape.
        Assert.Contains("d.drillLimit", body, StringComparison.Ordinal);
        Assert.Contains("\"Drill_Sealed\"", body, StringComparison.Ordinal);
        Assert.Contains("drillSaid(d, d.drillLimit)", body, StringComparison.Ordinal);
        Assert.IsTrue(
            body.IndexOf("d.drillFailure", StringComparison.Ordinal) < body.IndexOf("d.drillLimit", StringComparison.Ordinal),
            "a failure outranks a limit: a drill that failed says so whatever it also could not prove");
    }

    [TestMethod]
    public void Possession_TheTiers_AreTheServicesCountsNamedByProof()
    {
        var script = AppJs();
        var body = FunctionBody(script, "verificationTiers");

        // Contract 1.32: which proof the possession word rests on. Both
        // counts come from the service's row — never re-derived — and a
        // zero tier is left unsaid rather than printed as "0 by digest",
        // which a pre-1.32 service would otherwise say of every row.
        Assert.Contains("d.verifiedSealed", body, StringComparison.Ordinal);
        Assert.Contains("d.verifiedDigest", body, StringComparison.Ordinal);
        Assert.Contains("\"Tier_Tag\"", body, StringComparison.Ordinal);
        Assert.Contains("\"Tier_Digest\"", body, StringComparison.Ordinal);
        Assert.Contains("> 0", body, StringComparison.Ordinal);
        Assert.Contains("esc(POSSESSION[d.verification] ?? d.verification)}${verificationTiers(d)}", script, StringComparison.Ordinal);
    }

    [TestMethod]
    public void Drill_TheFailureText_ComesFromTheServiceAndIsEscaped()
    {
        var script = AppJs();
        var body = FunctionBody(script, "drillLabel");
        var said = FunctionBody(script, "drillSaid");

        // The drill's own words reach the page, so they go through the
        // escape like every other service string — a restore failure detail
        // can carry a captured file's path, which is attacker-influenced
        // content by definition. They reach the page in a word's hole, in a
        // span marked with the language they were said in (ADR-0238
        // Amendment 7), escaped there; the word's own text and the time are
        // escaped as the word is said.
        Assert.Contains("drillSaid(d, d.drillFailure)", body, StringComparison.Ordinal);
        Assert.Contains("wordHtml(\"Drill_When\", esc(rel(d.drilledAt)), `<span${saidIn(d.drillLanguage)}>${esc(said)}</span>`)", said, StringComparison.Ordinal);
    }

    [TestMethod]
    public void Drill_TheDestinationBody_OffersADrillNow_ForItsOwnSetAndDestination()
    {
        var script = AppJs();
        var body = FunctionBody(script, "renderSetCard");

        // FR-DRL-003: the button sits under the drill's row, names its own
        // pair, and is never drawn disabled by a re-derived rule; the service
        // says when a pair has nothing there to drill (ADR-0028 §8).
        Assert.Contains("data-action=\"drill\"", body, StringComparison.Ordinal);
        Assert.Contains("data-set=\"${esc(set.setName)}\" data-destination=\"${esc(d.name)}\"", body, StringComparison.Ordinal);
        Assert.IsTrue(
            body.IndexOf("drillLabel(d)", StringComparison.Ordinal)
                < body.IndexOf("data-action=\"drill\"", StringComparison.Ordinal),
            "the drill button belongs under the drill's own row");

        // The action asks the service for that pair, and reports its lines.
        var action = script[script.IndexOf("async \"drill\"(el)", StringComparison.Ordinal)..];
        action = action[..action.IndexOf("\n  },", StringComparison.Ordinal)];
        Assert.Contains("command: \"run_drill\"", action, StringComparison.Ordinal);
        Assert.Contains("backupSetName: el.dataset.set", action, StringComparison.Ordinal);
        Assert.Contains("destinationName: el.dataset.destination", action, StringComparison.Ordinal);
        Assert.Contains("result.lines", action, StringComparison.Ordinal);
        Assert.Contains("refreshStatus()", action, StringComparison.Ordinal);
    }

    [TestMethod]
    public void Drill_TheRow_IsOnTheDestinationBodyBesidePossession()
    {
        var body = FunctionBody(AppJs(), "renderSetCard");

        // Beside Possession rather than in the glance: a drill age is a fact
        // somebody checks, not one they scan. The card's caption line stays
        // about what the destination holds now.
        Assert.Contains("\"Dest_RestoreDrill\"", body, StringComparison.Ordinal);
        Assert.Contains("drillLabel(d)", body, StringComparison.Ordinal);

        // Below the expand, not in it: in the rendered markup the drill row
        // comes after the caption, which stays about what the destination
        // holds right now.
        Assert.IsTrue(
            body.IndexOf("dest-caption", StringComparison.Ordinal)
                < body.IndexOf("drillLabel(d)", StringComparison.Ordinal),
            "the drill row belongs in the destination body, under the glance");
    }
}
