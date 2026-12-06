using System.Runtime.Versioning;
using System.Text.Json;
using FallbackPlan.Api;
using FallbackPlan.Api.Transport;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Api.Tests;

/// <summary>
/// The 1.7 additions (ADR-0037) ride the same wire as everything else: each
/// new command crosses the local binding typed, discriminators and optional
/// fields intact, and each new result comes back as itself.
/// </summary>
[TestClass]
public sealed class ConfigurationContractTests : IDisposable
{
    private readonly string _state = Path.Combine(
        Path.GetTempPath(), "fbp-api", Guid.NewGuid().ToString("n")[..12]);

    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromSeconds(30));

    public ConfigurationContractTests() => Directory.CreateDirectory(_state);

    public void Dispose()
    {
        _timeout.Dispose();
        try
        {
            Directory.Delete(_state, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [TestMethod]
    public void ContractVersion_AFullWalkOnASchedule_IsRecordedAtOneEightyTwo()
    {
        // Deliberately exact: bumping Current without landing here is how a
        // minor stops meaning anything (the convention since 1.2).
        Assert.AreEqual("1.108", ContractVersion.Current.ToString());
    }

    [TestMethod]
    public void APlansCopies_CrossUnderTheirWireNames_AndAnOlderServicesPlanSaysNothingOfThem()
    {
        // Contract 1.102 (ADR-0075 Amendment 1): how many blobs the run
        // opens, and the other copies it reads from with how many each serves.
        var plan = JsonSerializer.Serialize<ServiceResult>(
            new RestorePlanResult(1, 10, [], Blobs: 4, ReadFrom: [new RestoreCopyDescriptor("vault", 3)]),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"blobs\":4", plan, StringComparison.Ordinal);
        Assert.Contains("\"read_from\":[{\"name\":\"vault\",\"blobs\":3,", plan, StringComparison.Ordinal);

        var older = JsonSerializer.Deserialize<ServiceResult>(
            """{"result":"restore_plan","files":1,"bytes":10,"missing_objects":[]}""", FrameCodec.SerializerOptions);
        Assert.IsInstanceOfType<RestorePlanResult>(older, out var read);
        Assert.IsNull(read.Blobs);
        Assert.IsNull(read.ReadFrom);
    }

    [TestMethod]
    public void ACopysReadBytes_CrossUnderTheirWireName_AndAnOlderServicesCopySaysNoneOfThem()
    {
        // Contract 1.103 (ADR-0075 Amendment 3): how many of the plan's read
        // bytes each other copy serves, beside how many of its blobs.
        var plan = JsonSerializer.Serialize<ServiceResult>(
            new RestorePlanResult(1, 10, [], Blobs: 4, ReadFrom: [new RestoreCopyDescriptor("vault", 3, ReadBytes: 3_072)]),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"read_from\":[{\"name\":\"vault\",\"blobs\":3,\"read_bytes\":3072}]", plan, StringComparison.Ordinal);

        var older = JsonSerializer.Deserialize<ServiceResult>(
            """{"result":"restore_plan","files":1,"bytes":10,"missing_objects":[],"blobs":4,"read_from":[{"name":"vault","blobs":3}]}""",
            FrameCodec.SerializerOptions);
        Assert.IsInstanceOfType<RestorePlanResult>(older, out var read);
        Assert.IsNull(Assert.ContainsSingle(read.ReadFrom!).ReadBytes, "a 1.102 service's copy says nothing of its bytes");
    }

    [TestMethod]
    public void TheCopiesARunReadFrom_CrossUnderTheirWireName_AndAnOlderServicesRunSaysNothingOfThem()
    {
        // Contract 1.104 (ADR-0075 Amendment 4): each other copy a restore
        // read from, with the blobs it served and the bytes it gave the run.
        var result = JsonSerializer.Serialize<ServiceResult>(
            new RestoreResult(2, 0, "/out", "complete", ReadFrom: [new RestoreCopyDescriptor("vault", 3, ReadBytes: 3_072)]),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"read_from\":[{\"name\":\"vault\",\"blobs\":3,\"read_bytes\":3072}]", result, StringComparison.Ordinal);

        var older = JsonSerializer.Deserialize<ServiceResult>(
            """{"result":"restore","restored":2,"failed":0,"output_directory":"/out","outcome":"complete"}""",
            FrameCodec.SerializerOptions);
        Assert.IsInstanceOfType<RestoreResult>(older, out var read);
        Assert.IsNull(read.ReadFrom, "a pre-1.104 service's run says nothing of the copies it read from");
    }

    [TestMethod]
    public void TheBytesARunRead_CrossUnderTheirWireName_AndAnOlderServicesRunSaysNothingOfThem()
    {
        // Contract 1.105 (ADR-0075 Amendment 5): every byte the run's stores
        // gave it, the store it restores from and each other copy alike.
        var result = JsonSerializer.Serialize<ServiceResult>(
            new RestoreResult(2, 0, "/out", "complete", ReadBytes: 9_216), FrameCodec.SerializerOptions);
        Assert.Contains("\"read_bytes\":9216", result, StringComparison.Ordinal);

        var older = JsonSerializer.Deserialize<ServiceResult>(
            """{"result":"restore","restored":2,"failed":0,"output_directory":"/out","outcome":"complete"}""",
            FrameCodec.SerializerOptions);
        Assert.IsInstanceOfType<RestoreResult>(older, out var read);
        Assert.IsNull(read.ReadBytes, "a pre-1.105 service's run says nothing of what it read");
    }

    [TestMethod]
    public void FoldersOpenedWider_CrossUnderTheirWireName_AndAnOlderServiceSaysNothingOfThem()
    {
        // Contract 1.81 (FR-RST-003, ADR-0178 Amendment 4): a plan says how
        // many folders the restore makes would be opened wider, apart from
        // the files.
        var plan = JsonSerializer.Serialize<ServiceResult>(
            new RestorePlanResult(1, 10, [], OpenedWider: 1, OpenedWiderFolders: 2), FrameCodec.SerializerOptions);

        Assert.Contains("\"opened_wider\":1", plan, StringComparison.Ordinal);
        Assert.Contains("\"opened_wider_folders\":2", plan, StringComparison.Ordinal);
        Assert.IsInstanceOfType<RestorePlanResult>(
            JsonSerializer.Deserialize<ServiceResult>(
                """{"result":"restore_plan","files":1,"bytes":10,"missing_objects":[],"opened_wider":1}""", FrameCodec.SerializerOptions),
            out var older);
        Assert.IsNull(older.OpenedWiderFolders, "a service before 1.81 says nothing of folders");
    }

    [TestMethod]
    public void AcknowledgingWiderAccess_CrossesUnderItsWireName_AndAClientThatNeverHeardOfIt_GoesNoFurther()
    {
        // Contract 1.80 (FR-RST-003, ADR-0178 Amendment 1): a run and a
        // resume go past files their folder would open wider only when told,
        // and a plan says how many such files there are.
        var run = JsonSerializer.Serialize<ServiceCommand>(
            new RunRestoreCommand(new string('a', 32), null, "/srv/restored", AcknowledgeWiderAccess: true), FrameCodec.SerializerOptions);
        var resume = JsonSerializer.Serialize<ServiceCommand>(
            new ResumeRestoreCommand("0123456789abcdef", AcknowledgeWiderAccess: true), FrameCodec.SerializerOptions);
        var plan = JsonSerializer.Serialize<ServiceResult>(new RestorePlanResult(1, 10, [], OpenedWider: 1), FrameCodec.SerializerOptions);

        Assert.Contains("\"acknowledge_wider_access\":true", run, StringComparison.Ordinal);
        Assert.Contains("\"acknowledge_wider_access\":true", resume, StringComparison.Ordinal);
        Assert.Contains("\"opened_wider\":1", plan, StringComparison.Ordinal);

        Assert.IsInstanceOfType<RunRestoreCommand>(
            JsonSerializer.Deserialize<ServiceCommand>(
                $$"""{"command":"run_restore","snapshot_id":"{{new string('a', 32)}}","output_directory":"/srv/restored"}""",
                FrameCodec.SerializerOptions),
            out var bareRun);
        Assert.IsFalse(bareRun.AcknowledgeWiderAccess, "a client that never heard of the refusal must not go past it");
        Assert.IsInstanceOfType<ResumeRestoreCommand>(
            JsonSerializer.Deserialize<ServiceCommand>("""{"command":"resume_restore","run":"0123456789abcdef"}""", FrameCodec.SerializerOptions),
            out var bareResume);
        Assert.IsFalse(bareResume.AcknowledgeWiderAccess);
        Assert.IsInstanceOfType<RestorePlanResult>(
            JsonSerializer.Deserialize<ServiceResult>(
                """{"result":"restore_plan","files":1,"bytes":10,"missing_objects":[]}""", FrameCodec.SerializerOptions),
            out var older);
        Assert.IsNull(older.OpenedWider, "a service before 1.80 says nothing of it");
    }

    [TestMethod]
    public void LettingAKeptReceiptGo_CrossesUnderItsWireName()
    {
        // Contract 1.79 (FR-RST-004, ADR-0140): the service lets one run's
        // kept receipt go, by the run's name alone.
        Assert.AreEqual(
            """{"command":"forget_restore_receipt","run":"0123456789abcdef"}""",
            JsonSerializer.Serialize<ServiceCommand>(new ForgetRestoreReceiptCommand("0123456789abcdef"), FrameCodec.SerializerOptions));
    }

    [TestMethod]
    public void WhatAKeptReceiptsRunRead_CrossesUnderItsWireName_AndAPre1106ServiceSaysNothingOfIt()
    {
        // Contract 1.106 (FR-RST-004, ADR-0075 Amendment 7): every byte a kept
        // run's stores gave it, as its receipt keeps it.
        var listed = JsonSerializer.Serialize<ServiceResult>(
            new RestoreReceiptsResult(
                [new RestoreReceiptDescriptor("0123456789abcdef", "complete", 1_000, new string('e', 32), "/srv/restored", 3, 0, 0, 0, 0, ReadBytes: 9_216)],
                1),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"read_bytes\":9216", listed, StringComparison.Ordinal);
        Assert.IsInstanceOfType<RestoreReceiptsResult>(
            JsonSerializer.Deserialize<ServiceResult>(
                """{"result":"restore_receipts","receipts":[{"run":"0123456789abcdef","restored":3,"found_in_place":0,"skipped":0,"failed":0,"degraded":0}],"total":1}""",
                FrameCodec.SerializerOptions),
            out var older);
        Assert.IsNull(Assert.ContainsSingle(older.Receipts).ReadBytes, "a pre-1.106 service says nothing of what a kept run read");
    }

    [TestMethod]
    public void TheCopiesAKeptReceiptsRunReadFrom_CrossUnderTheirWireNames_AndAPre1107ServiceSaysNothingOfThem()
    {
        // Contract 1.107 (FR-RST-004, ADR-0075 Amendment 9): each other copy a
        // kept run read from, with the blobs and bytes it gave, as its receipt
        // keeps them.
        var listed = JsonSerializer.Serialize<ServiceResult>(
            new RestoreReceiptsResult(
                [new RestoreReceiptDescriptor("0123456789abcdef", "complete", 1_000, new string('e', 32), "/srv/restored", 3, 0, 0, 0, 0, ReadBytes: 9_216, ReadFrom: [new RestoreCopyDescriptor("vault", 2, 8_192)])],
                1),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"read_from\":[{\"name\":\"vault\",\"blobs\":2,\"read_bytes\":8192}]", listed, StringComparison.Ordinal);
        Assert.IsInstanceOfType<RestoreReceiptsResult>(
            JsonSerializer.Deserialize<ServiceResult>(
                """{"result":"restore_receipts","receipts":[{"run":"0123456789abcdef","restored":3,"found_in_place":0,"skipped":0,"failed":0,"degraded":0,"read_bytes":9216}],"total":1}""",
                FrameCodec.SerializerOptions),
            out var older);
        Assert.IsNull(Assert.ContainsSingle(older.Receipts).ReadFrom, "a pre-1.107 service names no copy a kept run read from");
    }

    [TestMethod]
    public void WhatAKeptReceiptRestoredAsTheVersionBefore_CrossesUnderItsWireName_AndAPre188ServiceSaysNone()
    {
        // Contract 1.88 (FR-RST-004, ADR-0194 Amendment 2): how many of a kept
        // run's files were restored as the version backed up before.
        var listed = JsonSerializer.Serialize<ServiceResult>(
            new RestoreReceiptsResult(
                [new RestoreReceiptDescriptor("0123456789abcdef", "complete", 1_000, new string('e', 32), "/srv/restored", 3, 0, 0, 0, 0, EarlierVersions: 2)],
                1),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"earlier_versions\":2", listed, StringComparison.Ordinal);
        Assert.IsInstanceOfType<RestoreReceiptsResult>(
            JsonSerializer.Deserialize<ServiceResult>(
                """{"result":"restore_receipts","receipts":[{"run":"0123456789abcdef","restored":3,"found_in_place":0,"skipped":0,"failed":0,"degraded":0}],"total":1}""",
                FrameCodec.SerializerOptions),
            out var older);
        Assert.AreEqual(0L, Assert.ContainsSingle(older.Receipts).EarlierVersions);
    }

    [TestMethod]
    public void WhatAKeptReceiptResumedWithin_CrossesUnderItsWireName_AndAPre178ServiceSaysNone()
    {
        // Contract 1.78 (FR-RST-004, ADR-0134): how many of a kept run's
        // files were resumed from the parts its run had assembled.
        var listed = JsonSerializer.Serialize<ServiceResult>(
            new RestoreReceiptsResult(
                [new RestoreReceiptDescriptor("0123456789abcdef", "complete", 1_000, new string('e', 32), "/srv/restored", 3, 0, 0, 0, 0, ResumedWithin: 2)],
                1),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"resumed_within\":2", listed, StringComparison.Ordinal);
        Assert.IsInstanceOfType<RestoreReceiptsResult>(
            JsonSerializer.Deserialize<ServiceResult>(
                """{"result":"restore_receipts","receipts":[{"run":"0123456789abcdef","restored":3,"found_in_place":0,"skipped":0,"failed":0,"degraded":0}],"total":1}""",
                FrameCodec.SerializerOptions),
            out var older);
        Assert.AreEqual(0L, Assert.ContainsSingle(older.Receipts).ResumedWithin);
    }

    [TestMethod]
    public void WhatARunLeftUnfinishedHolds_CrossesUnderItsWireName_AndAPre177ServiceSaysNone()
    {
        // Contract 1.77 (FR-RST-008, ADR-0133): what the parts a run kept
        // hold under the service's state directory.
        var listed = JsonSerializer.Serialize<ServiceResult>(
            new RestoreRunsResult([new RestoreRunDescriptor("0123456789abcdef", new string('e', 32), "docs", "/srv/restored", 1_000, Held: 9)]),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"held\":9", listed, StringComparison.Ordinal);
        Assert.IsInstanceOfType<RestoreRunsResult>(
            JsonSerializer.Deserialize<ServiceResult>(
                $$"""{"result":"restore_runs","runs":[{"run":"0123456789abcdef","snapshot_id":"{{new string('e', 32)}}","began_at":1000}]}""",
                FrameCodec.SerializerOptions),
            out var older);
        Assert.AreEqual(0L, Assert.ContainsSingle(older.Runs).Held);
    }

    [TestMethod]
    public void WhatARestoreResumedWithin_CrossesUnderItsWireName_AndAPre176ServiceSaysNone()
    {
        // Contract 1.76 (FR-RST-008, ADR-0130): the files a resume took up
        // from the parts its run had assembled.
        var answered = JsonSerializer.Serialize<ServiceResult>(
            new RestoreResult(3, 0, "/srv/restored", "complete", ResumedWithin: 2), FrameCodec.SerializerOptions);

        Assert.Contains("\"resumed_within\":2", answered, StringComparison.Ordinal);
        Assert.IsInstanceOfType<RestoreResult>(
            JsonSerializer.Deserialize<ServiceResult>(
                """{"result":"restore","restored":3,"failed":0,"output_directory":"/srv/restored","outcome":"complete"}""",
                FrameCodec.SerializerOptions),
            out var older);
        Assert.AreEqual(0L, older.ResumedWithin);
    }

    [TestMethod]
    public void WhatARestoreDidNotRestore_CrossesUnderItsWireNames_ThroughASource()
    {
        // Contract 1.75 (FR-RST-004, ADR-0127): a kept receipt's files that
        // were not restored, asked through a source of the set it records.
        Assert.AreEqual(
            """{"command":"get_restore_receipt","run":"0123456789abcdef","source":"src-1","limit":200}""",
            JsonSerializer.Serialize<ServiceCommand>(
                new GetRestoreReceiptCommand("0123456789abcdef", "src-1", 200), FrameCodec.SerializerOptions));

        var answered = JsonSerializer.Serialize<ServiceResult>(
            new RestoreReceiptResult(
                new RestoreReceiptDescriptor(
                    "0123456789abcdef", "partial", 2_000, new string('e', 32), "/srv/restored", 1, 0, 0, 1, 0,
                    Set: "docs", SetId: new string('a', 32)),
                [new RestoreReceiptItemDescriptor("lost.txt", "failed", "no copy would read")],
                Unlisted: 3),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"result\":\"restore_receipt\"", answered, StringComparison.Ordinal);
        Assert.Contains("\"set_id\":\"" + new string('a', 32) + "\"", answered, StringComparison.Ordinal);
        Assert.Contains("\"path\":\"lost.txt\"", answered, StringComparison.Ordinal);
        Assert.Contains("\"outcome\":\"failed\"", answered, StringComparison.Ordinal);
        Assert.Contains("\"detail\":\"no copy would read\"", answered, StringComparison.Ordinal);
        Assert.Contains("\"unlisted\":3", answered, StringComparison.Ordinal);
        Assert.IsInstanceOfType<RestoreReceiptResult>(
            JsonSerializer.Deserialize<ServiceResult>(answered, FrameCodec.SerializerOptions), out var read);
        Assert.AreEqual("lost.txt", Assert.ContainsSingle(read.Items).Path);
        Assert.AreEqual(3, read.Unlisted);
        Assert.AreEqual(new string('a', 32), read.Receipt.SetId);
    }

    [TestMethod]
    public void ARestoreReceiptListed_NamesTheSetItsRunRestored_UnderItsWireName()
    {
        // Contract 1.74 (FR-RST-004, ADR-0126): the set a receipt names; a
        // receipt that names none, kept before 1.74 or by a run that knew
        // none, crosses with none.
        var listed = JsonSerializer.Serialize<ServiceResult>(
            new RestoreReceiptsResult(
            [
                new RestoreReceiptDescriptor(
                    "0123456789abcdef", "complete", 2_000, new string('e', 32), "/srv/restored", 1, 0, 0, 0, 0, Set: "docs"),
            ],
            Total: 1),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"set\":\"docs\"", listed, StringComparison.Ordinal);
        Assert.IsInstanceOfType<RestoreReceiptsResult>(
            JsonSerializer.Deserialize<ServiceResult>(listed, FrameCodec.SerializerOptions), out var read);
        Assert.AreEqual("docs", Assert.ContainsSingle(read.Receipts).Set);

        var older = """{"result":"restore_receipts","receipts":[{"run":"0123456789abcdef","restored":1}],"total":1}""";
        Assert.IsInstanceOfType<RestoreReceiptsResult>(
            JsonSerializer.Deserialize<ServiceResult>(older, FrameCodec.SerializerOptions), out var before);
        Assert.IsNull(Assert.ContainsSingle(before.Receipts).Set);
    }

    [TestMethod]
    public void TheRestoreReceiptsKept_CrossUnderTheirWireNames_AndNameNoneOfTheBackupsFiles()
    {
        // Contract 1.73 (FR-RST-004, ADR-0125): each run's kept receipt, as
        // what became of its files and where it wrote them, never the paths.
        Assert.AreEqual(
            """{"command":"list_restore_receipts","limit":50}""",
            JsonSerializer.Serialize<ServiceCommand>(new ListRestoreReceiptsCommand(50), FrameCodec.SerializerOptions));
        Assert.AreEqual(
            """{"command":"list_restore_receipts","limit":null}""",
            JsonSerializer.Serialize<ServiceCommand>(new ListRestoreReceiptsCommand(), FrameCodec.SerializerOptions));

        var listed = JsonSerializer.Serialize<ServiceResult>(
            new RestoreReceiptsResult(
            [
                new RestoreReceiptDescriptor(
                    "0123456789abcdef", "partial", 2_000, new string('e', 32), "/srv/restored",
                    Restored: 3, FoundInPlace: 1, Skipped: 2, Failed: 1, Degraded: 1),
                new RestoreReceiptDescriptor(
                    "fedcba9876543210", null, null, null, null, 0, 0, 0, 0, 0, Problem: "not a receipt"),
            ],
            Total: 7),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"result\":\"restore_receipts\"", listed, StringComparison.Ordinal);
        Assert.Contains("\"run\":\"0123456789abcdef\"", listed, StringComparison.Ordinal);
        Assert.Contains("\"outcome\":\"partial\"", listed, StringComparison.Ordinal);
        Assert.Contains("\"ended_at\":2000", listed, StringComparison.Ordinal);
        Assert.Contains($"\"snapshot_id\":\"{new string('e', 32)}\"", listed, StringComparison.Ordinal);
        Assert.Contains("\"written_to\":\"/srv/restored\"", listed, StringComparison.Ordinal);
        Assert.Contains("\"restored\":3", listed, StringComparison.Ordinal);
        Assert.Contains("\"found_in_place\":1", listed, StringComparison.Ordinal);
        Assert.Contains("\"skipped\":2", listed, StringComparison.Ordinal);
        Assert.Contains("\"failed\":1", listed, StringComparison.Ordinal);
        Assert.Contains("\"degraded\":1", listed, StringComparison.Ordinal);
        Assert.Contains("\"problem\":\"not a receipt\"", listed, StringComparison.Ordinal);
        Assert.Contains("\"total\":7", listed, StringComparison.Ordinal);
        Assert.DoesNotContain("\"path", listed, StringComparison.Ordinal);
        Assert.DoesNotContain("\"items", listed, StringComparison.Ordinal);

        Assert.IsInstanceOfType<RestoreReceiptsResult>(
            JsonSerializer.Deserialize<ServiceResult>(listed, FrameCodec.SerializerOptions), out var read);
        Assert.HasCount(2, read.Receipts);
        Assert.AreEqual(7, read.Total);
        Assert.AreEqual("not a receipt", read.Receipts[1].Problem);
    }

    [TestMethod]
    public void APlanOfAResume_CrossesUnderItsWireNames_AndSaysWhatTheRunLanded()
    {
        // Contract 1.72 (FR-RST-008, ADR-0120): a plan names the run it
        // continues, a run left unfinished is planned by its name alone, and
        // the plan says how many files the run already landed.
        var planned = JsonSerializer.Serialize<ServiceCommand>(
            new PlanRestoreCommand(new string('e', 32), null, "src-1", OutputDirectory: "/srv/restored", Resume: "0123456789abcdef"),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"command\":\"plan_restore\"", planned, StringComparison.Ordinal);
        Assert.Contains("\"resume\":\"0123456789abcdef\"", planned, StringComparison.Ordinal);

        var byName = JsonSerializer.Serialize<ServiceCommand>(
            new PlanResumeRestoreCommand("0123456789abcdef", "src-1"), FrameCodec.SerializerOptions);
        Assert.Contains("\"command\":\"plan_resume_restore\"", byName, StringComparison.Ordinal);
        Assert.Contains("\"run\":\"0123456789abcdef\"", byName, StringComparison.Ordinal);
        Assert.Contains("\"source\":\"src-1\"", byName, StringComparison.Ordinal);
        Assert.IsInstanceOfType<PlanResumeRestoreCommand>(
            JsonSerializer.Deserialize<ServiceCommand>(byName, FrameCodec.SerializerOptions), out var read);
        Assert.AreEqual("0123456789abcdef", read.Run);

        var plan = JsonSerializer.Serialize<ServiceResult>(new RestorePlanResult(2, 9, [], Landed: 1), FrameCodec.SerializerOptions);
        Assert.Contains("\"landed\":1", plan, StringComparison.Ordinal);
        Assert.IsInstanceOfType<RestorePlanResult>(
            JsonSerializer.Deserialize<ServiceResult>(plan, FrameCodec.SerializerOptions), out var answered);
        Assert.AreEqual(1L, answered.Landed);
    }

    [TestMethod]
    public void TheRestoreRunsLeftUnfinished_CrossUnderTheirWireNames_AndNameNoneOfTheBackupsFiles()
    {
        // Contract 1.71 (FR-RST-008, ADR-0115): each run the service began
        // and has not seen finish, with what it was asked but the paths.
        Assert.AreEqual(
            """{"command":"list_restore_runs"}""",
            JsonSerializer.Serialize<ServiceCommand>(new ListRestoreRunsCommand(), FrameCodec.SerializerOptions));

        var listed = JsonSerializer.Serialize<ServiceResult>(
            new RestoreRunsResult(
            [
                new RestoreRunDescriptor(
                    "0123456789abcdef", new string('e', 32), "docs", "/srv/restored", 1_000, Target: "folder",
                    Existing: "rename", InPlace: true),
            ]),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"result\":\"restore_runs\"", listed, StringComparison.Ordinal);
        Assert.Contains("\"run\":\"0123456789abcdef\"", listed, StringComparison.Ordinal);
        Assert.Contains($"\"snapshot_id\":\"{new string('e', 32)}\"", listed, StringComparison.Ordinal);
        Assert.Contains("\"set\":\"docs\"", listed, StringComparison.Ordinal);
        Assert.Contains("\"output_directory\":\"/srv/restored\"", listed, StringComparison.Ordinal);
        Assert.Contains("\"began_at\":1000", listed, StringComparison.Ordinal);
        Assert.Contains("\"existing\":\"rename\"", listed, StringComparison.Ordinal);
        Assert.Contains("\"in_place\":true", listed, StringComparison.Ordinal);
        Assert.DoesNotContain("\"path", listed, StringComparison.Ordinal);

        Assert.IsInstanceOfType<RestoreRunsResult>(
            JsonSerializer.Deserialize<ServiceResult>(listed, FrameCodec.SerializerOptions), out var read);
        Assert.AreEqual("0123456789abcdef", Assert.ContainsSingle(read.Runs).Run);
    }

    [TestMethod]
    public void ARunLeftUnfinished_IsResumedAndLetGo_ByItsNameAlone_UnderTheirWireNames()
    {
        var resume = JsonSerializer.Serialize<ServiceCommand>(
            new ResumeRestoreCommand("0123456789abcdef", "src-1", IgnoreFreeSpace: true), FrameCodec.SerializerOptions);

        Assert.Contains("\"command\":\"resume_restore\"", resume, StringComparison.Ordinal);
        Assert.Contains("\"run\":\"0123456789abcdef\"", resume, StringComparison.Ordinal);
        Assert.Contains("\"source\":\"src-1\"", resume, StringComparison.Ordinal);
        Assert.Contains("\"ignore_free_space\":true", resume, StringComparison.Ordinal);

        Assert.AreEqual(
            """{"command":"forget_restore_run","run":"0123456789abcdef"}""",
            JsonSerializer.Serialize<ServiceCommand>(new ForgetRestoreRunCommand("0123456789abcdef"), FrameCodec.SerializerOptions));
    }

    [TestMethod]
    public void AnAzureBlobDestination_CrossesWithItsAddress_AndWhichCredentialIsHeld_AndWhenItLapses()
    {
        // ADR-0093, FR-DEST-005: an Azure Blob destination is declared over the
        // wire like any other, with the fields that address it. Which kind of
        // credential the service holds crosses, and when a shared access
        // signature stops being honoured; the credential never does.
        var declared = JsonSerializer.Serialize(
            new DestinationDescriptor(
                null, "cloud", "azure-blob", Path: null, Fingerprint: null, Endpoint: null,
                Prefix: "site-a", AccessKeyStored: true, Account: "fbptestaccount", Container: "family-backups",
                AuthorisedBy: "sas", SignatureExpires: "2026-12-31T00:00:00Z"),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"account\":\"fbptestaccount\"", declared, StringComparison.Ordinal);
        Assert.Contains("\"container\":\"family-backups\"", declared, StringComparison.Ordinal);
        Assert.Contains("\"authorised_by\":\"sas\"", declared, StringComparison.Ordinal);
        Assert.Contains("\"signature_expires\":\"2026-12-31T00:00:00Z\"", declared, StringComparison.Ordinal);

        // A pre-1.61 descriptor names none of them and reads as before.
        var old = JsonSerializer.Deserialize<DestinationDescriptor>(
            """{"id":null,"name":"cloud","kind":"s3","path":null,"fingerprint":null,"endpoint":"https://objects.example.net","bucket":"family-backups","access_key_stored":true}""",
            FrameCodec.SerializerOptions)!;
        Assert.IsNull(old.Account);
        Assert.IsNull(old.Container);
        Assert.IsNull(old.AuthorisedBy);
        Assert.IsNull(old.SignatureExpires);
        Assert.IsTrue(old.AccessKeyStored);
    }

    [TestMethod]
    public void SetDestinationCredentials_AnAzureBlobCredential_CrossesWithItsKind_AndNoKeyId()
    {
        // NFR-SEC-009, ADR-0093: an account key or a shared access signature
        // crosses in the same envelope field, under the kind that says how to
        // open it. Neither has a key id; a pre-1.61 request names no kind and
        // is the access key it always was.
        var asked = JsonSerializer.Serialize<ServiceCommand>(
            new SetDestinationCredentialsCommand("cloud", null, "00ff", Kind: "sas"), FrameCodec.SerializerOptions);

        Assert.Contains("\"kind\":\"sas\"", asked, StringComparison.Ordinal);
        Assert.Contains("\"access_key_id\":null", asked, StringComparison.Ordinal);

        Assert.IsInstanceOfType<SetDestinationCredentialsCommand>(
            JsonSerializer.Deserialize<ServiceCommand>(
                """{"command":"set_destination_credentials","destination_name":"cloud","access_key_id":"AKIDCLOUD0001","envelope":"00ff"}""",
                FrameCodec.SerializerOptions),
            out var older);
        Assert.IsNull(older.Kind);
        Assert.AreEqual("AKIDCLOUD0001", older.AccessKeyId);
    }

    [TestMethod]
    public void AnS3Destination_CrossesWithItsAddress_AndWhetherItsAccessKeyIsHeld()
    {
        // ADR-0091, FR-DEST-005: an S3-compatible destination is declared over
        // the wire like any other, with the fields that address it. Whether the
        // service holds its access key crosses; the key never does.
        var declared = JsonSerializer.Serialize(
            new DestinationDescriptor(
                null, "cloud", "s3", Path: null, Fingerprint: null, Endpoint: "https://objects.example.net",
                Bucket: "family-backups", Region: "eu-test-1", Prefix: "site-a", Addressing: "virtual-host",
                AccessKeyStored: true),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"bucket\":\"family-backups\"", declared, StringComparison.Ordinal);
        Assert.Contains("\"region\":\"eu-test-1\"", declared, StringComparison.Ordinal);
        Assert.Contains("\"prefix\":\"site-a\"", declared, StringComparison.Ordinal);
        Assert.Contains("\"addressing\":\"virtual-host\"", declared, StringComparison.Ordinal);
        Assert.Contains("\"access_key_stored\":true", declared, StringComparison.Ordinal);

        // A pre-1.60 descriptor names none of them and reads as before.
        var old = JsonSerializer.Deserialize<DestinationDescriptor>(
            """{"id":null,"name":"usb","kind":"local-path","path":"/mnt/vault","fingerprint":null,"endpoint":null}""",
            FrameCodec.SerializerOptions)!;
        Assert.IsNull(old.Bucket);
        Assert.IsNull(old.AccessKeyStored);
    }

    [TestMethod]
    public void SetDestinationCredentials_CrossesUnderItsWireNames_WithTheSecretOnlyAsAnEnvelope()
    {
        // NFR-SEC-009: the secret access key crosses only sealed, as hex, in
        // the field every sealed secret on this surface takes.
        var asked = JsonSerializer.Serialize<ServiceCommand>(
            new SetDestinationCredentialsCommand("cloud", "AKIDCLOUD0001", "00ff"), FrameCodec.SerializerOptions);

        Assert.Contains("\"command\":\"set_destination_credentials\"", asked, StringComparison.Ordinal);
        Assert.Contains("\"destination_name\":\"cloud\"", asked, StringComparison.Ordinal);
        Assert.Contains("\"access_key_id\":\"AKIDCLOUD0001\"", asked, StringComparison.Ordinal);
        Assert.Contains("\"envelope\":\"00ff\"", asked, StringComparison.Ordinal);
    }

    [TestMethod]
    public void RunDrillCommand_CrossesUnderItsWireNames_AndItsAnswerComesBackAsItself()
    {
        // FR-DRL-003: a drill on request names its pair the way sync and
        // verify_destination do, and either name left out means every one.
        var asked = JsonSerializer.Serialize<ServiceCommand>(
            new RunDrillCommand("docs", "vault"), FrameCodec.SerializerOptions);

        Assert.Contains("\"command\":\"run_drill\"", asked, StringComparison.Ordinal);
        Assert.Contains("\"backup_set_name\":\"docs\"", asked, StringComparison.Ordinal);
        Assert.Contains("\"destination_name\":\"vault\"", asked, StringComparison.Ordinal);

        Assert.IsInstanceOfType<RunDrillCommand>(
            JsonSerializer.Deserialize<ServiceCommand>("""{"command":"run_drill"}""", FrameCodec.SerializerOptions),
            out var every);
        Assert.IsNull(every.BackupSetName);
        Assert.IsNull(every.DestinationName);

        // The counts cross beside the lines, so an exit code never has to be
        // recovered by parsing prose.
        var answered = JsonSerializer.Serialize<ServiceResult>(
            new DrillResult(["docs -> vault: could not restore — the replica would not open"], Failed: 1, NotDrilled: 2),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"result\":\"drill\"", answered, StringComparison.Ordinal);
        Assert.Contains("\"failed\":1", answered, StringComparison.Ordinal);
        Assert.Contains("\"not_drilled\":2", answered, StringComparison.Ordinal);
        Assert.IsInstanceOfType<DrillResult>(
            JsonSerializer.Deserialize<ServiceResult>(answered, FrameCodec.SerializerOptions), out var back);
        Assert.AreEqual(1, back.Failed);
        Assert.AreEqual(2, back.NotDrilled);
        Assert.ContainsSingle(back.Lines);
    }

    [TestMethod]
    public void PlanRestoreCommand_CarriesTheRunsShape_UnderItsWireNames_AndNamesNoFolderUnlessTold()
    {
        // FR-RST-003: a plan answers for the run it plans, so it is told where
        // the run would write and how. A pre-1.53 client tells it nothing, and
        // is answered as before.
        var asked = JsonSerializer.Serialize<ServiceCommand>(
            new PlanRestoreCommand(
                new string('a', 32), null,
                OutputDirectory: "/srv/restored", Target: "folder", Existing: "overwrite", InPlace: true),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"command\":\"plan_restore\"", asked, StringComparison.Ordinal);
        Assert.Contains("\"output_directory\":\"/srv/restored\"", asked, StringComparison.Ordinal);
        Assert.Contains("\"target\":\"folder\"", asked, StringComparison.Ordinal);
        Assert.Contains("\"existing\":\"overwrite\"", asked, StringComparison.Ordinal);
        Assert.Contains("\"in_place\":true", asked, StringComparison.Ordinal);

        Assert.IsInstanceOfType<PlanRestoreCommand>(
            JsonSerializer.Deserialize<ServiceCommand>(
                $$"""{"command":"plan_restore","snapshot_id":"{{new string('a', 32)}}"}""", FrameCodec.SerializerOptions),
            out var bare);
        Assert.IsNull(bare.OutputDirectory);
        Assert.IsNull(bare.Target);
        Assert.IsNull(bare.Existing);
        Assert.IsFalse(bare.InPlace);
    }

    [TestMethod]
    public void RunRestoreCommand_IgnoresFreeSpaceOnlyWhenTold()
    {
        var asked = JsonSerializer.Serialize<ServiceCommand>(
            new RunRestoreCommand(new string('a', 32), null, "/srv/restored", IgnoreFreeSpace: true),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"ignore_free_space\":true", asked, StringComparison.Ordinal);

        Assert.IsInstanceOfType<RunRestoreCommand>(
            JsonSerializer.Deserialize<ServiceCommand>(
                $$"""{"command":"run_restore","snapshot_id":"{{new string('a', 32)}}","output_directory":"/srv/restored"}""",
                FrameCodec.SerializerOptions),
            out var bare);
        Assert.IsFalse(bare.IgnoreFreeSpace, "a client that never heard of the check must not skip it");
    }

    [TestMethod]
    public void RunRestoreCommand_ResumesOnlyTheRunItNames()
    {
        // Contract 1.67 (FR-RST-008, ADR-0109): a restore names the run it
        // continues, by the name of the folder that run landed in.
        var asked = JsonSerializer.Serialize<ServiceCommand>(
            new RunRestoreCommand(new string('a', 32), null, "/srv/restored", Resume: "0123456789abcdef"),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"resume\":\"0123456789abcdef\"", asked, StringComparison.Ordinal);

        // A pre-1.67 client sends none, and its restore resumes nothing.
        Assert.IsInstanceOfType<RunRestoreCommand>(
            JsonSerializer.Deserialize<ServiceCommand>(
                $$"""{"command":"run_restore","snapshot_id":"{{new string('a', 32)}}","output_directory":"/srv/restored"}""",
                FrameCodec.SerializerOptions),
            out var bare);
        Assert.IsNull(bare.Resume);
    }

    [TestMethod]
    public void RestoreResult_SaysHowManyFilesWereFoundInPlace_UnderItsWireName()
    {
        // Contract 1.67: the files a resumed run left as they stood, because
        // they already held the snapshot's content.
        var modern = JsonSerializer.Serialize<ServiceResult>(
            new RestoreResult(2, 0, "/srv/restored/.fbp-quarantine/0123456789abcdef", "complete", FoundInPlace: 1),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"found_in_place\":1", modern, StringComparison.Ordinal);

        // A pre-1.67 service's result carries none, and reads as having found
        // nothing in place.
        var old = modern.Replace(",\"found_in_place\":1", "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");
        Assert.IsInstanceOfType<RestoreResult>(
            JsonSerializer.Deserialize<ServiceResult>(old, FrameCodec.SerializerOptions), out var read);
        Assert.AreEqual(0, read.FoundInPlace);
    }

    [TestMethod]
    public void RestoreResult_NamesTheRunAResumeOfItGives_UnderItsWireName()
    {
        // Contract 1.68 (FR-RST-008, ADR-0110): the name a client sends back
        // as resume, so none has to read it out of a path.
        var modern = JsonSerializer.Serialize<ServiceResult>(
            new RestoreResult(2, 1, "/srv/restored/.fbp-quarantine/0123456789abcdef", "failed", Run: "0123456789abcdef"),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"run\":\"0123456789abcdef\"", modern, StringComparison.Ordinal);

        // A pre-1.68 service's result names none, and offers no resume.
        var old = modern.Replace(",\"run\":\"0123456789abcdef\"", "", StringComparison.Ordinal);
        Assert.AreNotEqual(modern, old, "the strip must have removed the field, or the old frame proves nothing");
        Assert.IsInstanceOfType<RestoreResult>(
            JsonSerializer.Deserialize<ServiceResult>(old, FrameCodec.SerializerOptions), out var read);
        Assert.IsNull(read.Run);
    }

    [TestMethod]
    public void RestorePlanResult_CarriesWhatItWritesAndTheSpaceItNeeds_UnderTheirWireNames()
    {
        var result = JsonSerializer.Serialize<ServiceResult>(
            new RestorePlanResult(
                2, 9_000, [],
                WriteBytes: 4_096,
                Space:
                [
                    new RestoreSpaceDescriptor("/srv/restored", 16_384, 1_000),
                    new RestoreSpaceDescriptor("/tmp", 8_192, null, Working: true),
                ]),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"result\":\"restore_plan\"", result, StringComparison.Ordinal);
        Assert.Contains("\"write_bytes\":4096", result, StringComparison.Ordinal);
        Assert.Contains("\"space\":[", result, StringComparison.Ordinal);
        Assert.Contains("\"directory\":\"/srv/restored\"", result, StringComparison.Ordinal);
        Assert.Contains("\"needed_bytes\":16384", result, StringComparison.Ordinal);
        Assert.Contains("\"available_bytes\":1000", result, StringComparison.Ordinal);
        Assert.Contains("\"working\":true", result, StringComparison.Ordinal);

        Assert.IsInstanceOfType<RestorePlanResult>(
            JsonSerializer.Deserialize<ServiceResult>(result, FrameCodec.SerializerOptions), out var read);
        Assert.AreEqual(4_096L, read.WriteBytes);
        Assert.IsNotNull(read.Space);
        Assert.HasCount(2, read.Space);
        Assert.IsNull(read.Space[1].AvailableBytes, "a platform that would not say crosses as unknown, never as zero");
    }

    [TestMethod]
    public void RestoreResult_CarriesWhatItDidNotApply_UnderItsWireName()
    {
        var result = JsonSerializer.Serialize<ServiceResult>(
            new RestoreResult(2, 0, "/srv/restored", "complete", NotApplied: ["accessed_at not applied to 2 item(s)"]),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"not_applied\":[\"accessed_at not applied to 2 item(s)\"]", result, StringComparison.Ordinal);
        Assert.IsInstanceOfType<RestoreResult>(
            JsonSerializer.Deserialize<ServiceResult>(result, FrameCodec.SerializerOptions), out var read);
        Assert.IsNotNull(read.NotApplied);
        Assert.ContainsSingle(read.NotApplied);
    }

    [TestMethod]
    public void ExportDiagnosticsCommand_CrossesUnderItsWireNames_AndAsksForNoPathsUnlessTold()
    {
        // NFR-PRIV-003: paths are a per-bundle opt-in, so the field's absence
        // must read as "no" on a service that never saw it named (ADR-0081).
        var asked = JsonSerializer.Serialize<ServiceCommand>(
            new ExportDiagnosticsCommand(IncludePaths: true), FrameCodec.SerializerOptions);

        Assert.Contains("\"command\":\"export_diagnostics\"", asked, StringComparison.Ordinal);
        Assert.Contains("\"include_paths\":true", asked, StringComparison.Ordinal);
        Assert.IsInstanceOfType<ExportDiagnosticsCommand>(
            JsonSerializer.Deserialize<ServiceCommand>(
                """{"command":"export_diagnostics"}""", FrameCodec.SerializerOptions),
            out var bare);
        Assert.IsFalse(bare.IncludePaths);
    }

    [TestMethod]
    public void DiagnosticBundleResult_CrossesUnderItsWireNames_WithItsBytesIntact()
    {
        byte[] content = [0x50, 0x4b, 0x03, 0x04, 0x00, 0xff];
        var result = JsonSerializer.Serialize<ServiceResult>(
            new DiagnosticBundleResult(
                "fallbackplan-diagnostics-20261004-120000Z.zip", Convert.ToBase64String(content), IncludesPaths: false,
                ["README.txt", "log.txt"], LogRecords: 12, LogRecordsLeftOut: 3),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"result\":\"diagnostic_bundle\"", result, StringComparison.Ordinal);
        Assert.Contains("\"file_name\":\"fallbackplan-diagnostics-20261004-120000Z.zip\"", result, StringComparison.Ordinal);
        Assert.Contains($"\"content_base64\":\"{Convert.ToBase64String(content)}\"", result, StringComparison.Ordinal);
        Assert.Contains("\"includes_paths\":false", result, StringComparison.Ordinal);
        Assert.Contains("\"log_records_left_out\":3", result, StringComparison.Ordinal);

        Assert.IsInstanceOfType<DiagnosticBundleResult>(
            JsonSerializer.Deserialize<ServiceResult>(result, FrameCodec.SerializerOptions), out var read);
        CollectionAssert.AreEqual(content, Convert.FromBase64String(read.ContentBase64));
        CollectionAssert.AreEqual(new[] { "README.txt", "log.txt" }, read.Entries.ToArray());
        Assert.AreEqual(12, read.LogRecords);
    }

    [TestMethod]
    public void DiagnosticBundleResult_TheLargestBundle_FitsAFrameOnceEncoded()
    {
        // The service trims the log until the bundle is under this; the
        // ceiling is chosen so that its base64 and the envelope around it
        // still clear the frame cap with room to spare.
        Assert.IsLessThan(FrameCodec.MaximumFrameBytes, (DiagnosticBundleResult.MaximumContentBytes / 3 * 4) + 64 * 1024);
    }

    [TestMethod]
    public void DeleteSnapshotsCommand_CrossesUnderItsWireNames_AndNeverCarriesWhoAsked()
    {
        // FR-GC-013: who asked is the connection's to say, from the session it
        // presented, and never the client's. The field exists only in process.
        var setId = new string('b', 32);
        var snapshot = new string('5', 64);
        var command = JsonSerializer.Serialize<ServiceCommand>(
            new DeleteSnapshotsCommand(setId, [snapshot], Apply: true, ReclaimGrant: "c0ffee") { Actor = "mallory" },
            FrameCodec.SerializerOptions);

        Assert.Contains("\"command\":\"delete_snapshots\"", command, StringComparison.Ordinal);
        Assert.Contains($"\"set_id\":\"{setId}\"", command, StringComparison.Ordinal);
        Assert.Contains($"\"snapshot_ids\":[\"{snapshot}\"]", command, StringComparison.Ordinal);
        Assert.Contains("\"reclaim_grant\":\"c0ffee\"", command, StringComparison.Ordinal);
        Assert.DoesNotContain("mallory", command, StringComparison.Ordinal);

        Assert.IsInstanceOfType<DeleteSnapshotsCommand>(
            JsonSerializer.Deserialize<ServiceCommand>(
                command.Replace("\"apply\":true", "\"apply\":true,\"actor\":\"mallory\"", StringComparison.Ordinal),
                FrameCodec.SerializerOptions),
            out var read);
        Assert.IsNull(read.Actor);
        Assert.IsTrue(read.Apply);
        Assert.AreEqual(snapshot, Assert.ContainsSingle(read.SnapshotIds));
    }

    [TestMethod]
    public void DeleteSnapshotsResult_EachSnapshotsOutcome_CrossesUnderItsWireNames()
    {
        var setId = new string('b', 32);
        var snapshot = new string('5', 64);
        var result = JsonSerializer.Serialize<ServiceResult>(
            new DeleteSnapshotsResult(
                setId, Applied: true, [new SnapshotDeletionOutcome(snapshot, "pending", ["usb"])], ["a line"]),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"state\":\"pending\"", result, StringComparison.Ordinal);
        Assert.Contains("\"awaiting\":[\"usb\"]", result, StringComparison.Ordinal);
        Assert.IsInstanceOfType<DeleteSnapshotsResult>(
            JsonSerializer.Deserialize<ServiceResult>(result, FrameCodec.SerializerOptions), out var read);
        Assert.IsTrue(read.Applied);
        Assert.AreEqual("usb", Assert.ContainsSingle(Assert.ContainsSingle(read.Snapshots).Awaiting));
    }

    [TestMethod]
    public void SnapshotDescriptor_ADeletionStillPending_CrossesUnderItsWireName()
    {
        // FR-GC-013: a requested snapshot stays listed until every copy has
        // let it go, and says which copies it is waiting on.
        var listed = JsonSerializer.Serialize<ServiceResult>(
            new SnapshotsResult([new SnapshotDescriptor(new string('5', 64), new string('b', 32), 1, 1, 3)
            {
                DeletionPending = ["usb"],
            }]),
            FrameCodec.SerializerOptions);

        Assert.Contains("\"deletion_pending\":[\"usb\"]", listed, StringComparison.Ordinal);
        Assert.IsInstanceOfType<SnapshotsResult>(
            JsonSerializer.Deserialize<ServiceResult>(listed, FrameCodec.SerializerOptions), out var read);
        Assert.AreEqual("usb", Assert.ContainsSingle(Assert.ContainsSingle(read.Snapshots).DeletionPending!));
    }

    [TestMethod]
    public void RetentionCommand_ItsGrantsPerSet_CrossUnderTheirWireName()
    {
        // FR-GC-008: a set adopted from a destination keeps the salt it was
        // born under, so one grant cannot authorise every set; the map is
        // keyed by set id.
        var setId = new string('b', 32);
        var command = JsonSerializer.Serialize<ServiceCommand>(
            new RetentionCommand(true, ReclaimGrants: new Dictionary<string, string> { [setId] = "c0ffee" }),
            FrameCodec.SerializerOptions);
        Assert.Contains($"\"reclaim_grants\":{{\"{setId}\":\"c0ffee\"}}", command, StringComparison.Ordinal);

        Assert.IsInstanceOfType<RetentionCommand>(
            JsonSerializer.Deserialize<ServiceCommand>(command, FrameCodec.SerializerOptions), out var read);
        Assert.AreEqual("c0ffee", read.ReclaimGrants![setId]);

        // A pre-1.50 client sends none: one grant, or none, for every set.
        Assert.IsInstanceOfType<RetentionCommand>(
            JsonSerializer.Deserialize<ServiceCommand>(
                "{\"command\":\"retention\",\"apply\":true,\"reclaim_grant\":\"c0ffee\"}",
                FrameCodec.SerializerOptions),
            out var older);
        Assert.IsNull(older.ReclaimGrants);
        Assert.AreEqual("c0ffee", older.ReclaimGrant);
    }

    [TestMethod]
    public void ValidateSetDraftCommand_TheSetItDrafts_CrossesUnderItsWireName()
    {
        // FR-DEST-017's draft answer: the set a draft edits or would create,
        // so placement is judged as the save will judge it.
        var setId = new string('b', 32);
        var command = JsonSerializer.Serialize<ServiceCommand>(
            new ValidateSetDraftCommand(null, [], [], ["/data"], ["vault"], setId),
            FrameCodec.SerializerOptions);
        Assert.Contains($"\"set_id\":\"{setId}\"", command, StringComparison.Ordinal);

        Assert.IsInstanceOfType<ValidateSetDraftCommand>(
            JsonSerializer.Deserialize<ServiceCommand>(command, FrameCodec.SerializerOptions), out var read);
        Assert.AreEqual(setId, read.SetId);

        // A pre-1.49 client sends none: a draft that names no set.
        Assert.IsInstanceOfType<ValidateSetDraftCommand>(
            JsonSerializer.Deserialize<ServiceCommand>(
                "{\"command\":\"validate_set_draft\",\"schedule\":null,\"include_rules\":[],\"exclude_rules\":[]}",
                FrameCodec.SerializerOptions),
            out var older);
        Assert.IsNull(older.SetId);
    }

    [TestMethod]
    public void RestoreResult_TheFilesReadAroundDamage_CrossUnderTheirWireNames()
    {
        // FR-RST-007's answer: how many files were read from another copy
        // because a copy they were first read from was damaged or would not
        // read, and a sample of which, from where. The field names are the
        // contract; a rename here is a protocol break that compiles.
        var answer = JsonSerializer.Serialize<ServiceResult>(
            new RestoreResult(
                2, 0, "/out", "complete",
                ReadAround: 1,
                ReadAroundSample: ["docs/a.txt — read from destination 'spare', around destination 'vault'"]),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"read_around\":1", answer, StringComparison.Ordinal);
        Assert.Contains("\"read_around_sample\":[", answer, StringComparison.Ordinal);

        Assert.IsInstanceOfType<RestoreResult>(
            JsonSerializer.Deserialize<ServiceResult>(answer, FrameCodec.SerializerOptions), out var parsed);
        Assert.AreEqual(1L, parsed.ReadAround);
        Assert.Contains("destination 'spare'", Assert.ContainsSingle(parsed.ReadAroundSample!), StringComparison.Ordinal);

        // A pre-1.45 service sends neither, which reads as nothing read around.
        Assert.IsInstanceOfType<RestoreResult>(
            JsonSerializer.Deserialize<ServiceResult>(
                "{\"result\":\"restore\",\"restored\":2,\"failed\":0,\"output_directory\":\"/out\",\"outcome\":\"complete\"}",
                FrameCodec.SerializerOptions),
            out var older);
        Assert.AreEqual(0L, older.ReadAround);
        Assert.IsNull(older.ReadAroundSample);
    }

    [TestMethod]
    public void ServiceSettings_RoundTripUnderTheirWireNames()
    {
        // Two verbs and their answer. The discriminators and the field names
        // are the contract; a rename here is a protocol break that compiles.
        var get = JsonSerializer.Serialize<ServiceCommand>(
            new GetServiceSettingsCommand(), FrameCodec.SerializerOptions);
        Assert.Contains("\"command\":\"get_service_settings\"", get, StringComparison.Ordinal);
        Assert.IsInstanceOfType<GetServiceSettingsCommand>(
            JsonSerializer.Deserialize<ServiceCommand>(get, FrameCodec.SerializerOptions));

        var update = JsonSerializer.Serialize<ServiceCommand>(
            new UpdateServiceSettingsCommand("22:00-06:00", "40 MiB/s", 3), FrameCodec.SerializerOptions);
        Assert.Contains("\"command\":\"update_service_settings\"", update, StringComparison.Ordinal);
        Assert.Contains("\"background_window\":\"22:00-06:00\"", update, StringComparison.Ordinal);
        Assert.Contains("\"background_read_limit\":\"40 MiB/s\"", update, StringComparison.Ordinal);
        Assert.Contains("\"max_concurrent_backups\":3", update, StringComparison.Ordinal);
        Assert.IsInstanceOfType<UpdateServiceSettingsCommand>(
            JsonSerializer.Deserialize<ServiceCommand>(update, FrameCodec.SerializerOptions), out var parsed);
        Assert.AreEqual(new UpdateServiceSettingsCommand("22:00-06:00", "40 MiB/s", 3), parsed);

        var answer = JsonSerializer.Serialize<ServiceResult>(
            new ServiceSettingsResult("22:00-06:00", null, 3, EffectiveMaxConcurrentBackups: 2),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"result\":\"service_settings\"", answer, StringComparison.Ordinal);
        Assert.Contains("\"background_window\":\"22:00-06:00\"", answer, StringComparison.Ordinal);
        Assert.Contains("\"background_read_limit\":null", answer, StringComparison.Ordinal);
        Assert.Contains("\"max_concurrent_backups\":3", answer, StringComparison.Ordinal);
        Assert.Contains("\"effective_max_concurrent_backups\":2", answer, StringComparison.Ordinal);
    }

    [TestMethod]
    public void ServiceSettings_TheWriteBehindRoom_CrossesUnderItsWireName_AndAPre1101FrameKeepsIt()
    {
        // Contract 1.101 (ADR-0196 Amendment 10): the write-behind room is
        // set and read with the other settings.
        var update = JsonSerializer.Serialize<ServiceCommand>(
            new UpdateServiceSettingsCommand(null, null, null, WriteBehindRoom: "256 MiB"), FrameCodec.SerializerOptions);
        Assert.Contains("\"write_behind_room\":\"256 MiB\"", update, StringComparison.Ordinal);

        var answer = JsonSerializer.Serialize<ServiceResult>(
            new ServiceSettingsResult(null, null, null, EffectiveMaxConcurrentBackups: 2, WriteBehindRoom: "256 MiB"),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"write_behind_room\":\"256 MiB\"", answer, StringComparison.Ordinal);

        // A pre-1.101 client's request never names the field, which reads as
        // null, which keeps what the file says; a pre-1.101 service's answer
        // reads as none stated, the 1 GiB a file says by not naming it.
        var old = JsonSerializer.Deserialize<ServiceCommand>(
            """{"command":"update_service_settings","background_window":"22:00-06:00","background_read_limit":null,"max_concurrent_backups":null,"background_cpu_limit":null}""",
            FrameCodec.SerializerOptions);
        Assert.IsInstanceOfType<UpdateServiceSettingsCommand>(old, out var parsed);
        Assert.IsNull(parsed.WriteBehindRoom);

        var older = JsonSerializer.Deserialize<ServiceResult>(
            """{"result":"service_settings","background_window":null,"background_read_limit":null,"max_concurrent_backups":null,"effective_max_concurrent_backups":2,"background_cpu_limit":null}""",
            FrameCodec.SerializerOptions);
        Assert.IsInstanceOfType<ServiceSettingsResult>(older, out var settings);
        Assert.IsNull(settings.WriteBehindRoom);
    }

    [TestMethod]
    public void ServiceSettings_TheCpuLimit_CrossesUnderItsWireName_AndAPre198FrameKeepsIt()
    {
        // Contract 1.98 (ADR-0200 Amendment 1): the CPU limit is set and
        // read with the other settings.
        var update = JsonSerializer.Serialize<ServiceCommand>(
            new UpdateServiceSettingsCommand(null, null, null, BackgroundCpuLimit: "25%"), FrameCodec.SerializerOptions);
        Assert.Contains("\"background_cpu_limit\":\"25%\"", update, StringComparison.Ordinal);

        var answer = JsonSerializer.Serialize<ServiceResult>(
            new ServiceSettingsResult(null, null, null, EffectiveMaxConcurrentBackups: 2, BackgroundCpuLimit: "25%"),
            FrameCodec.SerializerOptions);
        Assert.Contains("\"background_cpu_limit\":\"25%\"", answer, StringComparison.Ordinal);

        // A pre-1.98 client's request never names the field, which reads as
        // null, which keeps what the file says; a pre-1.98 service's answer
        // reads as no limit stated.
        var old = JsonSerializer.Deserialize<ServiceCommand>(
            """{"command":"update_service_settings","background_window":"22:00-06:00","background_read_limit":null,"max_concurrent_backups":null}""",
            FrameCodec.SerializerOptions);
        Assert.IsInstanceOfType<UpdateServiceSettingsCommand>(old, out var parsed);
        Assert.IsNull(parsed.BackgroundCpuLimit);

        var older = JsonSerializer.Deserialize<ServiceResult>(
            """{"result":"service_settings","background_window":null,"background_read_limit":null,"max_concurrent_backups":null,"effective_max_concurrent_backups":2}""",
            FrameCodec.SerializerOptions);
        Assert.IsInstanceOfType<ServiceSettingsResult>(older, out var settings);
        Assert.IsNull(settings.BackgroundCpuLimit);
    }

    [TestMethod]
    public void UpgradeSetFormat_RoundTripsUnderItsWireName()
    {
        // The discriminator is the contract; a rename here is a protocol
        // break that compiles.
        var json = JsonSerializer.Serialize<ServiceCommand>(
            new UpgradeSetFormatCommand("docs"), FrameCodec.SerializerOptions);

        Assert.Contains("\"upgrade_set_format\"", json, StringComparison.Ordinal);
        Assert.IsInstanceOfType<UpgradeSetFormatCommand>(
            JsonSerializer.Deserialize<ServiceCommand>(json, FrameCodec.SerializerOptions), out var parsed);
        Assert.AreEqual("docs", parsed.SetName);
    }

    [TestMethod]
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("macos")]
    [SupportedOSPlatform("windows")]
    public async Task ConfigurationCommands_SentOverTheEndpoint_ArriveTypedWithTheirOptionalFields()
    {
        var service = new FakeService
        {
            Respond = command => command switch
            {
                UpsertBackupSetCommand => new AcknowledgedResult(),
                DeleteDestinationCommand => new ConfigurationChangeResult(["nothing was deleted"]),
                BrowseFoldersCommand => new FolderListingResult(
                    "/srv", "/", [new FolderDescriptor("data", "/srv/data", false, false)]),
                CreatePairingInviteCommand => new PairingInviteResult(
                    "code", "invite-1", 5UL, "127.0.0.1:9", null),
                ListNoticesCommand => new NoticesResult(
                    [new NoticeDescriptor("ab12cd34", "set-changed:x", "the message", 9UL, 11UL)]),
                AcknowledgeNoticeCommand => new AcknowledgedResult(),
                UnpairCommand => new ConfigurationChangeResult(["revoked"]),
                ListDirectoryCommand => new DirectoryResult(
                    "docs",
                    [new DirectoryEntryDescriptor("a.txt", "file", 12, ModifiedAt: 5UL, Change: "changed")],
                    Deleted: ["gone.txt"],
                    PreviousSnapshotId: "ff00"),
                OpenRestoreSourceCommand => new RestoreSourceOpenedResult(
                    "ab12cd34ef56ab78", "docs", "vault",
                    [
                        new SnapshotDescriptor(
                            new string('e', 32), new string('a', 32), 42UL, 1, 3,
                            ConsistencyMethod: 2),
                        new SnapshotDescriptor(new string('d', 32), new string('a', 32), 41UL, 1, 3),
                    ],
                    ["one blob would not open"]),
                CloseRestoreSourceCommand => new AcknowledgedResult(),
                RunRestoreCommand => new RestoreResult(
                    3, 1, "/out", "failed",
                    Skipped: 2, Degraded: 1, Displaced: 0, WrittenBeside: 1,
                    ReceiptPath: "/state/receipts/r1.json",
                    FailedSample: ["docs/a.txt — the store does not hold this blob"]),
                PreviewSetChangesCommand => new SetChangePreviewResult(
                    "docs", "ab12", 7UL, 40,
                    New: new ChangeBucketDescriptor(2, ["a.txt", "b.txt"]),
                    Updated: new ChangeBucketDescriptor(1, ["c.txt"]),
                    MetadataOnly: new ChangeBucketDescriptor(0, []),
                    Moved: new ChangeBucketDescriptor(0, []),
                    Deleted: new ChangeBucketDescriptor(3, ["d.txt"]),
                    NoLongerIncluded: new ChangeBucketDescriptor(5, ["e.txt"]),
                    Failures: 1,
                    SampleLimit: 20),
                _ => new AcknowledgedResult(),
            },
        };

        await using var listener = LocalServiceListener.Start(service, _state);
        await using var client = await LocalServiceClient.ConnectAsync(_state, "test", _timeout.Token);

        Assert.IsInstanceOfType<AcknowledgedResult>(await client.ExecuteAsync(
            new UpsertBackupSetCommand(new BackupSetDescriptor(
                new string('a', 32), "docs", "/data", "every 4h", ["photos/**"], ["*.iso"], ["vault"],
                new RetentionPolicyDescriptor(KeepDaily: 7, MinGenerations: 2),
                new Dictionary<string, RetentionPolicyDescriptor> { ["vault"] = new(KeepWeekly: 4) },
                Roots: [new BackupRootDescriptor("/data", "data"), new BackupRootDescriptor("/pics", "Photos")])),
            _timeout.Token));

        Assert.IsInstanceOfType<ConfigurationChangeResult>(
            await client.ExecuteAsync(new DeleteDestinationCommand("vault"), _timeout.Token), out var change);
        Assert.ContainsSingle(change.Lines);

        Assert.IsInstanceOfType<FolderListingResult>(
            await client.ExecuteAsync(new BrowseFoldersCommand("/srv"), _timeout.Token), out var listing);
        Assert.AreEqual("/srv/data", Assert.ContainsSingle(listing.Folders).Path);

        Assert.IsInstanceOfType<PairingInviteResult>(
            await client.ExecuteAsync(
                new CreatePairingInviteCommand("laptop", "stores-here", 1024, 60), _timeout.Token),
            out var invite);
        Assert.AreEqual("invite-1", invite.InviteId);

        Assert.IsInstanceOfType<SetChangePreviewResult>(
            await client.ExecuteAsync(
                new PreviewSetChangesCommand("docs", ExcludeRules: ["photos"], SampleLimit: 5), _timeout.Token),
            out var preview);
        Assert.AreEqual(2, preview.New.Count);
        Assert.AreEqual("d.txt", Assert.ContainsSingle(preview.Deleted.Sample));
        Assert.AreEqual(5, preview.NoLongerIncluded.Count);
        Assert.AreEqual(1, preview.Failures);

        Assert.IsInstanceOfType<NoticesResult>(
            await client.ExecuteAsync(new ListNoticesCommand(IncludeAcknowledged: true), _timeout.Token),
            out var notices);
        var listed = Assert.ContainsSingle(notices.Notices);
        Assert.AreEqual("set-changed:x", listed.Key);
        Assert.AreEqual(11UL, listed.AcknowledgedAt);

        Assert.IsInstanceOfType<AcknowledgedResult>(
            await client.ExecuteAsync(new AcknowledgeNoticeCommand("ab12cd34"), _timeout.Token));

        Assert.IsInstanceOfType<ConfigurationChangeResult>(
            await client.ExecuteAsync(
                new UnpairCommand("fp99", Notify: false, Endpoint: "10.0.0.9:7777"), _timeout.Token));

        Assert.IsInstanceOfType<DirectoryResult>(
            await client.ExecuteAsync(new ListDirectoryCommand("ab", "docs"), _timeout.Token), out var directory);
        var entry = Assert.ContainsSingle(directory.Entries);
        Assert.AreEqual(5UL, entry.ModifiedAt);
        Assert.AreEqual("changed", entry.Change);
        Assert.AreEqual("gone.txt", Assert.ContainsSingle(directory.Deleted!));
        Assert.AreEqual("ff00", directory.PreviousSnapshotId);

        Assert.IsInstanceOfType<SetChangePreviewResult>(
            await client.ExecuteAsync(
                new PreviewSetChangesCommand(
                    null, Roots: [new BackupRootDescriptor("/a", "A"), new BackupRootDescriptor("/b", "B")]),
                _timeout.Token));

        // The guided-restore verbs (1.11, ADR-0041): the source handle and
        // its snapshots come back typed, and the run's options — several
        // paths, the target and existing policies, in-place — arrive intact.
        Assert.IsInstanceOfType<RestoreSourceOpenedResult>(
            await client.ExecuteAsync(new OpenRestoreSourceCommand("docs", "vault"), _timeout.Token),
            out var opened);
        Assert.AreEqual("vault", opened.Location);
        Assert.HasCount(2, opened.Snapshots);
        Assert.AreEqual(42UL, opened.Snapshots[0].CapturedAt);
        Assert.ContainsSingle(opened.Warnings);

        // Both shapes of the consistency method cross the boundary: a service
        // that knows how the capture was taken, and one too old to say. Null
        // is not 1 — "captured live" and "would not say" are different answers
        // to someone deciding whether to trust a restored database
        // (specification 06 §6), and a codec that defaulted the absent one to
        // live would be inventing a promise.
        Assert.AreEqual((byte)2, opened.Snapshots[0].ConsistencyMethod);
        Assert.IsNull(opened.Snapshots[1].ConsistencyMethod);

        Assert.IsInstanceOfType<RestoreResult>(
            await client.ExecuteAsync(
                new RunRestoreCommand(
                    new string('e', 32), null, "/ignored",
                    Source: opened.SourceId,
                    Paths: ["docs/a.txt", "media"],
                    Target: "original",
                    Existing: "rename",
                    InPlace: true),
                _timeout.Token),
            out var ran);
        Assert.AreEqual(1L, ran.WrittenBeside);
        Assert.AreEqual("/state/receipts/r1.json", ran.ReceiptPath);
        Assert.AreEqual("failed", ran.Outcome);
        Assert.ContainsSingle(ran.FailedSample!);

        Assert.IsInstanceOfType<AcknowledgedResult>(
            await client.ExecuteAsync(new CloseRestoreSourceCommand(opened.SourceId), _timeout.Token));

        // What the service received is what was sent — optional fields intact.
        Assert.IsInstanceOfType<UpsertBackupSetCommand>(service.Received[0], out var upsert);
        Assert.AreEqual(7, upsert.Set.Retention?.KeepDaily);
        Assert.AreEqual(4, upsert.Set.DestinationRetention?["vault"].KeepWeekly);
        Assert.AreEqual("Photos", upsert.Set.Roots?[1].Label);
        Assert.IsInstanceOfType<PreviewSetChangesCommand>(
            service.Received.Last(command => command is PreviewSetChangesCommand), out var previewSent);
        Assert.AreEqual("B", Assert.ContainsSingle(
            previewSent.Roots!.Where(root => root.Path == "/b")).Label);
        Assert.IsInstanceOfType<CreatePairingInviteCommand>(service.Received[3], out var create);
        Assert.AreEqual(60, create.TimeToLiveMinutes);

        Assert.IsInstanceOfType<RunRestoreCommand>(
            Assert.ContainsSingle(service.Received.OfType<RunRestoreCommand>()), out var restoreSent);
        Assert.AreEqual("original", restoreSent.Target);
        Assert.AreEqual("rename", restoreSent.Existing);
        Assert.IsTrue(restoreSent.InPlace);
        Assert.AreEqual("media", restoreSent.Paths?[1]);
    }
}
