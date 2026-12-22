namespace FallbackPlan.Web.Tests;

/// <summary>
/// The console's live-progress arithmetic and lifecycle, pinned structurally
/// (FR-SVC-006): the job's meter is three equal stages over its counted plan's
/// files and holds below 100 while the run is live (ADR-0088 and its
/// Amendment 1), a destination's circle is what it holds rather than the
/// job's meter, the estimate runs on the bytes backed up and is displayed,
/// the overview shows a live job, and the event stream sleeps with the tab so
/// a backgrounded console holds no service subscription its own pollers have
/// abandoned.
/// </summary>
/// <remarks>
/// Like <see cref="SetupWizardScriptTests"/>: no browser, just the script's
/// own text, failing with the reason spelled out. The old ratio divided
/// files-handled by a "seen" figure that was the same wire field — pinned at
/// 100% for every run — and added the reused count on top of the done count
/// it is a subset of; these pins keep both mistakes dead.
/// </remarks>
[TestClass]
public sealed class ConsoleProgressScriptTests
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

    /// <summary>
    /// The named function's body, from its declaration to the next top-level
    /// declaration — coarse, and enough: the page's functions are declared
    /// at column zero.
    /// </summary>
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
    public void TheJobMeter_IsThreeEqualStagesOverTheCountedPlansFiles_AndHoldsBelowAHundred()
    {
        var script = AppJs();
        Assert.Contains("liveMeter(", FunctionBody(script, "renderLiveJob"), StringComparison.Ordinal,
            "the jobs card and the overview share one meter");

        var meter = FunctionBody(script, "liveMeter");
        Assert.Contains("progress?.filesBackedUp", meter, StringComparison.Ordinal,
            "the third stage is the files stored at every destination the run writes to, not what has been read");
        Assert.Contains("3 * total", meter, StringComparison.Ordinal,
            "scanned, processed and stored are three equal stages over the plan's files");
        Assert.Contains("progress?.bytesBackedUp", meter, StringComparison.Ordinal,
            "a 1.54 service's bytes backed up stand in for the files it does not count");
        Assert.Contains("Math.min(99", meter, StringComparison.Ordinal,
            "100% is a published snapshot, which a live job is not");
        Assert.Contains("totalFiles", meter, StringComparison.Ordinal,
            "the stages are divided by the run's counted plan, not a moving tally");
        Assert.Contains(
            "const handled = (progress?.filesDone ?? 0) + (progress?.filesFailed ?? 0)",
            meter,
            StringComparison.Ordinal,
            "handled is done plus failed — reused is a subset of done and must not be added again");
    }

    [TestMethod]
    public void TheCurrentFile_IsShownOnTheCard_TruncatedInTheMiddle()
    {
        var script = AppJs();
        var card = FunctionBody(script, "renderLiveJob");

        Assert.Contains("currentFile", card, StringComparison.Ordinal,
            "the card no longer names the file being processed (contract 1.22)");
        Assert.Contains("truncateMiddle(", card, StringComparison.Ordinal,
            "a long path is truncated in the middle — the volume and the leaf survive, the middle gives way");

        var truncate = FunctionBody(script, "truncateMiddle");
        Assert.Contains("…", truncate, StringComparison.Ordinal);
        Assert.Contains("title=", card, StringComparison.Ordinal,
            "the full path stays reachable — hover shows what the truncation hid");
    }

    [TestMethod]
    public void TheScanningStage_IsNamedWhileThePlanIsStillOpen()
    {
        // Before the totals land the run is walking the source to count it;
        // the card says so, in the words (ADR-0237), instead of showing a
        // meaningless bar.
        var card = FunctionBody(AppJs(), "renderLiveJob");
        Assert.Contains("\"Jobs_ScanningFound\"", card, StringComparison.Ordinal);
    }

    [TestMethod]
    public void ADestinationsCircle_IsWhatItHolds_NeverTheJobsMeter()
    {
        var script = AppJs();
        var card = FunctionBody(script, "renderSetCard");
        Assert.Contains("destHolding(", card, StringComparison.Ordinal,
            "each destination's circle is the share of the backup it holds");
        Assert.DoesNotContain("lm.ratio : destCompletion", card, StringComparison.Ordinal,
            "a destination's circle showed the job's meter, which moves while every file stays held");

        var holding = FunctionBody(script, "destHolding");
        Assert.Contains("d.inRun", holding, StringComparison.Ordinal,
            "only a destination the run writes to gains what the run stores");
        Assert.Contains("filesReused", holding, StringComparison.Ordinal,
            "a destination the run does not write to still holds what the run found unchanged");
        Assert.Contains("d.holdsNewest", holding, StringComparison.Ordinal,
            "100% needs the newest backup whole, its snapshot record included");
    }

    [TestMethod]
    public void TheEstimate_IsDerivedFromThePlanAndShownOnTheCard()
    {
        var script = AppJs();
        var estimator = FunctionBody(script, "jobEta");

        Assert.Contains("liveMeter(", estimator, StringComparison.Ordinal,
            "the estimate runs on the meter's own measure and plan, so it says when the bar fills");
        Assert.Contains("backedUpRate", estimator, StringComparison.Ordinal,
            "with the backed-up measure, the rate is bytes backed up");
        Assert.Contains("jobEta(", FunctionBody(script, "renderLiveJob"), StringComparison.Ordinal,
            "the jobs card shows the estimate");
    }

    [TestMethod]
    public void TheOverviewCard_ShowsTheSetsLiveJobProgress()
    {
        var card = FunctionBody(AppJs(), "renderSetCard");
        Assert.Contains("S.progress", card, StringComparison.Ordinal,
            "the overview must render the live run's progress, not only disable its buttons");
    }

    [TestMethod]
    public void TheThroughput_IsDerivedAndShownOnTheJobsCard()
    {
        var script = AppJs();
        var rate = FunctionBody(script, "jobRate");

        Assert.Contains("byteRate", rate, StringComparison.Ordinal,
            "throughput is bytes-per-second while content moves");
        Assert.Contains("\"Rate_FilesPerSecond\"", rate, StringComparison.Ordinal,
            "a reuse-heavy run moves no bytes; files-per-second is its honest rate");
        Assert.Contains("jobRate(", FunctionBody(script, "renderLiveJob"), StringComparison.Ordinal);
    }

    [TestMethod]
    public void TheDestinationReason_IsRenderedWithItsTimestamps()
    {
        var card = FunctionBody(AppJs(), "renderSetCard");

        // The service carries the cause (contract 1.22); the console renders
        // its words and, for the self-healing catch-up window, the two
        // timestamps the demotion compared — presentation only, never a
        // re-derivation (ADR-0028 §8).
        Assert.Contains("d.reason", card, StringComparison.Ordinal,
            "the destination row no longer renders the machine cause");
        Assert.Contains("catching-up", card, StringComparison.Ordinal);
        Assert.Contains("set.lastCompletedAt", card, StringComparison.Ordinal,
            "the catch-up note names the backup the destination is behind");
    }

    [TestMethod]
    public void TheCatchingUpChip_ReadsAsActivityNotAlarm()
    {
        var card = FunctionBody(AppJs(), "renderSetCard");

        // The chip choice keys off the wire reason — rendering the service's
        // answer, never re-deriving (ADR-0028 §8). Any other behind keeps
        // the warn chip.
        Assert.Contains("d.reason === \"catching-up\"", card, StringComparison.Ordinal);
        Assert.Contains("\"Dest_Syncing\"", card, StringComparison.Ordinal,
            "the catch-up window is activity in progress, not an alarm");
        Assert.Contains("accent", card, StringComparison.Ordinal);
    }

    [TestMethod]
    public void TheAwaitingFirstBackupChip_ReadsAsAWait_NotAsBehindOrInSync()
    {
        var card = FunctionBody(AppJs(), "renderSetCard");

        // A set with no snapshot yet gives its destinations nothing to hold
        // (ADR-0050 Amendment 2, contract 1.57). The chip says so from the
        // wire reason, never re-derived; "behind" would read as a copy that
        // fell short, and nothing has been owed yet.
        Assert.Contains("d.reason === \"awaiting-first-backup\"", card, StringComparison.Ordinal);
        Assert.Contains("\"Dest_AwaitingFirstBackup\"", card, StringComparison.Ordinal);
    }

    [TestMethod]
    public void TheOverviewDestinations_StackVerticallyInShipOrder()
    {
        var card = FunctionBody(AppJs(), "renderSetCard");

        Assert.Contains("details class=\"dest\"", card, StringComparison.Ordinal,
            "destinations are vertically stacked collapsible boxes, not a horizontal table");
        Assert.Contains("destPriority", card, StringComparison.Ordinal,
            "the stack orders by priority — the order backups ship (ADR-0047)");
        Assert.Contains("S.openDests", card, StringComparison.Ordinal,
            "an opened box must survive the overview's frequent re-renders");
    }

    [TestMethod]
    public void TheProtectionMap_CarriesTheVocabularyExactly()
    {
        // The console renders the service's derived state by name (ADR-0028
        // §8) — its map must be the normative vocabulary (NFR-OPS-002 as
        // amended), whole and nothing more: a missing row renders "?" for a
        // real state, and a dead row is a label waiting to drift.
        var script = AppJs();
        var literal = script[script.IndexOf("const PROTECTION = {", StringComparison.Ordinal)
            ..script.IndexOf("};", script.IndexOf("const PROTECTION = {", StringComparison.Ordinal), StringComparison.Ordinal)];
        var keys = System.Text.RegularExpressions.Regex.Matches(literal, @"^\s{2}(\w+):", System.Text.RegularExpressions.RegexOptions.Multiline)
            .Select(match => match.Groups[1].Value)
            .ToArray();

        CollectionAssert.AreEquivalent(
            Enum.GetNames<FallbackPlan.Domain.Status.ProtectionState>(), keys);
    }

    [TestMethod]
    public void TheGlance_GroupsWithoutCrossingNeverMergeRules()
    {
        // Five words for the collapsed row, grouped from the derived state.
        // The groupings NFR-OPS-002 forbids stay forbidden: captured never
        // reads like protected (a copy that dies with the machine is not
        // "Healthy"), and degraded never reads like unrecoverable. Each word
        // is named by its key (ADR-0237 Amendment 7), so a group is the states
        // that name one key.
        var script = AppJs();
        var literal = script[script.IndexOf("const GLANCE = {", StringComparison.Ordinal)
            ..script.IndexOf("};", script.IndexOf("const GLANCE = {", StringComparison.Ordinal), StringComparison.Ordinal)];
        var rows = System.Text.RegularExpressions.Regex.Matches(literal, @"^\s{2}(\w+):.*label: word\(""([^""]+)""\)", System.Text.RegularExpressions.RegexOptions.Multiline)
            .ToDictionary(match => match.Groups[1].Value, match => match.Groups[2].Value);

        CollectionAssert.AreEquivalent(
            Enum.GetNames<FallbackPlan.Domain.Status.ProtectionState>(), rows.Keys.ToArray());
        Assert.AreEqual("Glance_Healthy", rows["Protected"]);
        Assert.AreEqual("Glance_Healthy", rows["Verified"]);
        Assert.AreEqual("Glance_NeedsAttention", rows["Captured"],
            "captured grouped as Healthy would be PT-8's false confidence verbatim");
        Assert.AreEqual("Glance_NeedsAttention", rows["Degraded"]);
        Assert.AreEqual("Glance_Unrecoverable", rows["Unrecoverable"]);
        Assert.AreEqual("Glance_NeverBackedUp", rows["NeverBackedUp"]);
    }

    [TestMethod]
    public void TheOverviewSets_StackVerticallyAndCollapse()
    {
        var script = AppJs();
        var overview = FunctionBody(script, "drawOverview");
        var card = FunctionBody(script, "renderSetCard");

        // The destinations' own pattern, one level up: sets are a single
        // vertical stack of collapsible rows, not a grid of always-open
        // cards — a collapsed stack reads name and status at a glance.
        Assert.Contains("set-stack", overview, StringComparison.Ordinal,
            "sets stack vertically, full width");
        Assert.DoesNotContain("cols-2", overview, StringComparison.Ordinal,
            "the two-column card grid is gone from the overview");
        Assert.Contains("details class=\"set\"", card, StringComparison.Ordinal,
            "each set is a collapsible row");
        Assert.Contains("S.openSets", card, StringComparison.Ordinal,
            "an opened set must survive the overview's frequent re-renders");
    }

    [TestMethod]
    public void TheCollapsedSetSummary_CarriesNameStatusAndLiveProgressOnly()
    {
        // Sliced from the set-level row's own template — the destination
        // boxes earlier in the function have summaries of their own.
        var card = FunctionBody(AppJs(), "renderSetCard");
        var row = card[card.IndexOf("details class=\"set\"", StringComparison.Ordinal)..];
        var summary = row[row.IndexOf("<summary", StringComparison.Ordinal)
            ..row.IndexOf("</summary>", StringComparison.Ordinal)];
        var body = row[row.IndexOf("</summary>", StringComparison.Ordinal)..];

        // Clean by construction: the summary line is the set's name, one of
        // the five glance words ("Backing up" with a slim meter while a run
        // is live), nothing else. The precise derived state and everything
        // beneath it (roots, destinations, warnings, actions) wait behind
        // the expand.
        Assert.Contains("badge(glance", summary, StringComparison.Ordinal,
            "the collapsed row shows the glance word");
        Assert.Contains("\"Set_BackingUp\"", summary, StringComparison.Ordinal,
            "a live run is its own glance");
        Assert.Contains("set-live-mini", summary, StringComparison.Ordinal,
            "a running backup shows on the collapsed row as a slim meter");
        Assert.DoesNotContain("actions-row", summary, StringComparison.Ordinal,
            "buttons belong to the expanded body, not the glance line");
        Assert.Contains("badge(meta", body, StringComparison.Ordinal,
            "the precise derived state is the expanded card's first line");
        Assert.Contains("actions-row", body, StringComparison.Ordinal);
        Assert.Contains("${destinations}", body, StringComparison.Ordinal,
            "expanding a set is what reveals the per-destination stack");
    }

    [TestMethod]
    public void TheEventStream_SleepsWhileTheTabIsHidden()
    {
        // A hidden tab's pollers already pause; the SSE stream must pause
        // with them, or a backgrounded console keeps a service watch — and
        // therefore a hub subscription — alive that nobody is reading.
        var script = AppJs();
        var handler = FunctionBody(script, "applyVisibility");

        Assert.Contains("disconnectEvents()", handler, StringComparison.Ordinal,
            "hiding the tab must close the event stream");
        Assert.Contains("connectEvents()", handler, StringComparison.Ordinal,
            "showing the tab must reopen it");
        Assert.Contains("applyVisibility", script[script.IndexOf("visibilitychange", StringComparison.Ordinal)..], StringComparison.Ordinal,
            "the visibilitychange listener must run the lifecycle");
    }
}
