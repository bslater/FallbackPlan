namespace FallbackPlan.Web.Tests;

/// <summary>
/// The console's admin surface, pinned structurally (FR-SVC-017; ADR-0049):
/// the restart control exists on the Maintenance view, only for the Owner,
/// behind the confirm-word dialog, and its go-handler sends the verb and
/// drops the browser's dead session — the restart signs everybody out by
/// design. The set editor's shape is pinned here too: a summary with a dialog
/// per section for an edit, and six steps for a new set (FR-SVC-022); and a
/// material save says a backup under the new settings is on its way, not that
/// the next scheduled one will capture them (FR-SVC-009).
/// </summary>
[TestClass]
public sealed class ConsoleAdminScriptTests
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

    /// <summary>One action handler's body, sliced from its key to the next action key.</summary>
    private static string ActionBody(string script, string name)
    {
        var start = script.IndexOf($"\"{name}\"(", StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, $"app.js no longer declares the '{name}' action");

        var end = script.IndexOf("\n  \"", start + 1, StringComparison.Ordinal);
        var alt = script.IndexOf("\n  async \"", start + 1, StringComparison.Ordinal);
        if (alt >= 0 && (end < 0 || alt < end))
        {
            end = alt;
        }

        return end < 0 ? script[start..] : script[start..end];
    }

    [TestMethod]
    public void TheDialog_IsModal_AndOnlyItsButtonsClose()
    {
        // A shown dialog's only exits are its own accept and cancel buttons.
        // The backdrop click used to dismiss it, and the browser's Escape
        // was worse: it closed the native element while bypassing
        // closeDialog()'s teardown — the draft, the restore wizard's state
        // and its server-side source handle all leaked.
        var script = AppJs();

        Assert.Contains("addEventListener(\"cancel\"", script, StringComparison.Ordinal,
            "Escape must be intercepted, or it closes past the teardown");
        Assert.DoesNotContain("if (event.target === dialog) closeDialog()", script, StringComparison.Ordinal,
            "the backdrop click must not dismiss a modal");
    }

    [TestMethod]
    public void TheToasts_StayVisibleOverTheDialogTopLayer()
    {
        // showModal() puts the dialog in the browser's top layer, above any
        // z-index — so a toast raised while a dialog is open (a section
        // save's validation warning, a refusal from the service) was painted
        // behind the backdrop, dimmed and blurred into invisibility. The
        // toast host joins the top layer as a popover, promoted after the
        // dialog and therefore above it. A modal dialog leaves everything
        // outside it inert, so while one is open the host sits in it, where
        // a toast's own control can still be reached (ADR-0036 Amendment 31).
        var script = AppJs();

        Assert.Contains("placeToasts()", FunctionBody(script, "toast"), StringComparison.Ordinal,
            "a toast must be placed where it can be seen and reached");
        var place = FunctionBody(script, "placeToasts");
        Assert.Contains("showPopover", place, StringComparison.Ordinal,
            "the toasts' host must join the top layer");
        Assert.Contains("dialog.open ? dialog", place, StringComparison.Ordinal,
            "the toasts' host must sit in an open dialog");
    }

    [TestMethod]
    public void EveryDialog_CarriesAnExplicitExit()
    {
        // Button-only closing must trap nobody: every openDialog template
        // carries a close, a cancel, or a step-back of its own.
        var script = AppJs();

        // The restore wizard's shell interpolates its step body; the Cancel
        // lives in each step's own template — rstNav(), or the confirm and
        // report steps' hand-built close-dialog buttons.
        for (var step = 1; step <= 6; step++)
        {
            var body = FunctionBody(script, $"rstStep{step}");
            Assert.IsTrue(
                body.Contains("rstNav(", StringComparison.Ordinal)
                    || body.Contains("close-dialog", StringComparison.Ordinal),
                $"restore step {step} lost its Cancel/Back navigation");
        }

        var closers = new[] { "close-dialog", "sec-cancel", "set-cancel-all", "rstNav(", "${body}" };
        var index = 0;
        var sites = 0;
        while ((index = script.IndexOf("openDialog(`", index, StringComparison.Ordinal)) >= 0)
        {
            // The statement-closing "`);" — a row template nested inside the
            // dialog's own literal closes with "`)." and must not end the slice.
            var end = script.IndexOf("`);", index, StringComparison.Ordinal);
            Assert.IsTrue(end > index, "an openDialog template did not terminate");
            var template = script[index..end];
            Assert.IsTrue(
                closers.Any(closer => template.Contains(closer, StringComparison.Ordinal)),
                $"the dialog at index {index} has no explicit exit: {template[..Math.Min(120, template.Length)]}");
            index = end;
            sites++;
        }

        Assert.IsGreaterThanOrEqualTo(15, sites, "the sweep should have found the console's dialogs");
    }

    [TestMethod]
    public void TheSetEditor_OffersNoStorageShape()
    {
        // No set stages (ADR-0233 §1): the editor offers no choice of shape.
        // A new set is sent direct-ship, and an edit names none, so the
        // service keeps what stands.
        var script = AppJs();
        var sections = FunctionBody(script, "setSectionHtml");

        Assert.DoesNotContain("set-direct-ship", sections, StringComparison.Ordinal,
            "the editor still offers a staging shape");
        Assert.Contains("\"Editor_ShapeLead\"", sections, StringComparison.Ordinal,
            "the editor says every set ships straight to its destinations");
        Assert.Contains("directShip: E.isNew ? true : null", script, StringComparison.Ordinal,
            "a new set is sent direct-ship and an edit names no shape");
    }

    [TestMethod]
    public void TheSetEditor_LandsOnASummaryWithASectionPerSetting()
    {
        // The editor opens on a summary of what is set — each setting a row
        // of plain prose with its own Change… dialog — and nothing persists
        // until the one confirm at the end.
        var script = AppJs();
        var summary = FunctionBody(script, "renderSetSummary");

        foreach (var section in new[]
        {
            "sec-name", "sec-schedule", "sec-locations", "sec-exclusions",
            "sec-destinations", "sec-retention", "sec-other",
        })
        {
            Assert.Contains($"\"{section}\"", summary, StringComparison.Ordinal,
                $"the summary must offer the {section} dialog");
        }

        Assert.Contains("describeSchedule(", summary, StringComparison.Ordinal,
            "the schedule reads as prose, not the raw grammar");
        Assert.Contains("retentionProse(", summary, StringComparison.Ordinal,
            "retention reads as prose, not raw numbers");
        Assert.Contains("set-confirm-all", summary, StringComparison.Ordinal,
            "the summary carries the confirm-all step");
        Assert.Contains("set-cancel-all", summary, StringComparison.Ordinal,
            "and the cancel that discards every pending change");
    }

    [TestMethod]
    public void ANewSet_IsMadeInSixSteps_AndAnEditOpensTheSummary()
    {
        // FR-SVC-022: making a set walks its name, what it backs up and where
        // it goes, then its exclusions, retention and other settings, the
        // last three optional. Editing a set keeps the summary above. A step
        // stages into the draft; only Create reaches the service.
        var script = AppJs();

        var open = FunctionBody(script, "openSetEditor");
        Assert.Contains("renderSetWizard(", open, StringComparison.Ordinal, "a new set opens on the wizard");
        Assert.Contains("renderSetSummary(", open, StringComparison.Ordinal, "an existing set opens on its summary");

        var start = script.IndexOf("const NEW_SET_STEPS", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, start, "app.js no longer declares NEW_SET_STEPS");
        var steps = script[start..script.IndexOf("];", start, StringComparison.Ordinal)];
        var order = new[] { "name", "sources", "destinations", "exclusions", "retention", "other" }
            .Select(key => steps.IndexOf($"\"{key}\"", StringComparison.Ordinal))
            .ToList();
        Assert.IsTrue(order.All(index => index >= 0), "every step the wizard was asked for is declared");
        CollectionAssert.AreEqual(order.Order().ToList(), order, "the steps run in the order asked for");
        Assert.AreEqual(3, steps.Split("optional: true").Length - 1, "the last three steps are optional");

        Assert.DoesNotContain("applySetUpsert", ActionBody(script, "wiz-next"), StringComparison.Ordinal,
            "a step's Next stages into the draft and never saves");
        Assert.Contains("applySetUpsert(", ActionBody(script, "wiz-create"), StringComparison.Ordinal,
            "Create is the one save");
    }

    [TestMethod]
    public void TheSectionDialogs_StageIntoTheDraft_OnlyConfirmReachesTheService()
    {
        // A section's Save writes the draft and returns to the summary; the
        // service hears nothing until Confirm sends the one upsert — which
        // still runs the material-change comparison first (FR-SVC-009's
        // two-step rule).
        var script = AppJs();
        var sectionSave = ActionBody(script, "sec-save");

        Assert.Contains("E.touched", sectionSave, StringComparison.Ordinal,
            "a saved section marks the draft as pending");
        Assert.Contains("renderSetSummary(", sectionSave, StringComparison.Ordinal,
            "a saved section returns to the summary");
        Assert.DoesNotContain("applySetUpsert", sectionSave, StringComparison.Ordinal,
            "a section save must not reach the service");

        var confirm = ActionBody(script, "set-confirm-all");
        Assert.Contains("payloadFromDraft(", confirm, StringComparison.Ordinal);
        Assert.Contains("material", confirm, StringComparison.Ordinal,
            "the confirm still routes material edits through the comparison panel");
    }

    [TestMethod]
    public void TheScheduleAndRetention_ReadAsProse()
    {
        var script = AppJs();
        var schedule = FunctionBody(script, "describeSchedule");
        Assert.Contains("\"Schedule_Manual\"", schedule, StringComparison.Ordinal,
            "no schedule reads as the manual trigger it is");
        Assert.Contains("\"Schedule_EveryMinute\"", schedule, StringComparison.Ordinal,
            "units are spelled out, not the grammar's single letters");

        var retention = FunctionBody(script, "retentionProse");
        Assert.Contains("\"Prose_Everything\"", retention, StringComparison.Ordinal,
            "an empty policy is said plainly");
        Assert.Contains("\"Prose_AtLeast\"", retention, StringComparison.Ordinal,
            "the generation floor reads as a sentence");
    }

    [TestMethod]
    public void TheRestartControl_IsOnMaintenanceForTheOwnerAlone()
    {
        var maintenance = FunctionBody(AppJs(), "drawMaintenance");

        Assert.Contains("data-action=\"restart-service\"", maintenance, StringComparison.Ordinal);
        Assert.Contains("signedInRole === \"Owner\"", maintenance, StringComparison.Ordinal,
            "an operator would only be refused; the button renders for the Owner alone");
    }

    [TestMethod]
    public void TheRestart_IsBehindTheConfirmWord()
    {
        var open = ActionBody(AppJs(), "restart-service");
        Assert.Contains("data-word=\"restart\"", open, StringComparison.Ordinal,
            "a restart interrupts every run and signs everybody out — it is typed, never one-clicked");
    }

    [TestMethod]
    public void TheRestartGo_SendsTheVerbAndDropsTheDeadSession()
    {
        var go = ActionBody(AppJs(), "restart-service-go");
        Assert.Contains("restart_service", go, StringComparison.Ordinal);
        Assert.Contains("sessionExpired()", go, StringComparison.Ordinal,
            "the restart signs this browser out too (FR-USR-003); the page must not discover it refusal by refusal");
    }

    [TestMethod]
    public void AMaterialSave_SaysABackupUnderTheNewSettingsIsQueued_NotThatTheNextOneWillCapture()
    {
        var save = FunctionBody(AppJs(), "applySetUpsert");

        Assert.DoesNotContain("The next backup captures under the new settings", save, StringComparison.Ordinal,
            "a material save starts a backup under the new settings at once");
        Assert.Contains("material ? word(\"Saved_Queued\")", save, StringComparison.Ordinal,
            "a material save says the backup it queued, in the words of Page.resx");
    }
}
