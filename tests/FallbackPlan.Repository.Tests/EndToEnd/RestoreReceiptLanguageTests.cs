using System.Globalization;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Filesystem;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Restore;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.TestSupport;
using CatalogueDb = FallbackPlan.Repository.Catalogue.Catalogue;

namespace FallbackPlan.Repository.Tests.EndToEnd;

/// <summary>
/// A run's receipt names the language its run said its items in (NFR-UX-002,
/// ADR-0238 Amendment 4), so a page reading it long after, in another
/// language, can mark each item's reason with the language it is in. The
/// language is the run's words', not the culture it was asked in: a culture
/// the build has no words for is said in English. A run that wrote nothing
/// names it too, and a receipt kept before schema 14 names none. Which items
/// fail and why are held by the restore execution tests; this class does not
/// establish FR-RST-004.
/// </summary>
[TestClass]
public sealed class RestoreReceiptLanguageTests : ArchiveTestHarness
{
    private const string Run = "0123456789abcdef";

    private const string InTheWay = "a file is already at this destination and the policy is to fail";

    private static readonly byte[] SnapshotId = Enumerable.Repeat((byte)0xC6, 16).ToArray();

    private readonly string _output =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fbp-receipt-language", Guid.NewGuid().ToString("n"))).FullName;

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_output, recursive: true);

    [TestMethod]
    [DataRow("qps-ploc", "qps-ploc", DisplayName = "pseudo-localised")]
    [DataRow("en-AU", "en", DisplayName = "English in a region")]
    [DataRow("de-DE", "en", DisplayName = "a culture the build has no words for")]
    public async Task ARunsReceipt_NamesTheLanguageItsItemsAreSaidIn(string culture, string language)
    {
        Directory.CreateDirectory(Path.Combine(_output, "docs"));
        File.WriteAllText(Path.Combine(_output, "docs", "b.txt"), "theirs");

        var receipt = await InCultureAsync(culture, () => RestoreAsync(_output));

        Assert.AreEqual(language, receipt.Language, ignoreCase: true, CultureInfo.InvariantCulture);
        var detail = receipt.Items.Single(item => item.Path == "docs/b.txt").Detail;
        Assert.AreEqual(language == "en", detail == InTheWay, $"'{detail}' is said in {language}");
    }

    [TestMethod]
    public async Task ARunThatWroteNothing_NamesTheLanguageItSaidSoIn()
    {
        var blocker = Path.Combine(_output, "a-file");
        File.WriteAllText(blocker, "in the way");

        var receipt = await InCultureAsync("qps-ploc", () => RestoreAsync(Path.Combine(blocker, "under")));

        Assert.IsTrue(receipt.Items.All(item => item.Outcome == "failed"));
        Assert.AreEqual("qps-ploc", receipt.Language, ignoreCase: true, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public void AReceiptKeepsItsLanguage_AndOneKeptBeforeSchemaFourteenNamesNone()
    {
        var receipts = Path.Combine(_output, "receipts");
        var said = ReceiptOf() with { Language = "qps-ploc" };
        var json = File.ReadAllText(said.Keep(receipts, Run));

        Assert.Contains("\"language\": \"qps-ploc\"", json, StringComparison.Ordinal);
        Assert.AreEqual("qps-ploc", RestoreReceipt.ReadKept(receipts, Run)?.Receipt?.Language);

        var older = File.ReadAllText(ReceiptOf().Keep(receipts, Run));
        Assert.DoesNotContain("\"language\"", older, StringComparison.Ordinal);
        Assert.IsNull(RestoreReceipt.ReadKept(receipts, Run)?.Receipt?.Language);
        Assert.AreEqual(14, RestoreReceipt.CurrentSchemaVersion);
    }

    private static RestoreReceipt ReceiptOf() => new()
    {
        SchemaVersion = 13,
        SnapshotId = new string('e', 32),
        StartedAt = 10,
        CompletedAt = 20,
        Items = [new ReceiptItem { Path = "lost.txt", Outcome = "failed", Bytes = 0, Detail = "no copy would read" }],
        Displaced = [],
        WrittenTo = "/srv/restored",
        Outcome = RestoreOutcome.Failed,
    };

    private static async Task<T> InCultureAsync<T>(string name, Func<Task<T>> said)
    {
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(name);
        try
        {
            return await said();
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    private async Task<RestoreReceipt> RestoreAsync(string into)
    {
        var source = new FakeFileSystemSource();
        source.AddFile("docs/a.txt", [1]);
        source.AddFile("docs/b.txt", [2], fileId: 9_002);

        var store = CreateStore();
        using var keys = CreateKeys();
        using var credential = CreateCredential();
        using var catalogue = CatalogueDb.Open(Path.Combine(SpoolDirectory, $"items-{Guid.NewGuid():n}.db"), Repo);
        await new PublicationOrchestrator(
            SmallBlobPolicy, Repo, Writer, KeyGeneration.Zero, keys, credential, store,
            new WriterSequence(new FileSequenceStateStore(Path.Combine(SpoolDirectory, "sequence.txt"))),
            SpoolDirectory,
            FormatVersions.SealedDataPlane, observer: null, catalogue).PublishAsync(new SnapshotJob
            {
                Source = source,
                Roots = [new ScanRoot("/")],
                DeviceId = Enumerable.Repeat((byte)0x22, 16).ToArray(),
                BackupSetId = Enumerable.Repeat((byte)0x33, 16).ToArray(),
                SnapshotId = SnapshotId,
                NowUnixMilliseconds = 1_722_600_000_000,
                DeclaredMaxDurationMs = 3_600_000,
                ExpiryGeneration = 5,
                ClientVersion = "receipt-language/1.0",
            }, CancellationToken.None);

        using var reader = new RepositoryReader(Repo, keys, store, Authority);
        await reader.LoadBlobsAsync(CancellationToken.None);
        var target = RestoreTargetProfile.ForLocalPlatform();
        var plan = RestorePlanner.Plan(catalogue, SnapshotId, "docs", target);
        return await new RestoreExecutor(reader, target).ExecuteAsync(plan, into, new RestoreExecutionOptions
        {
            RunId = Run,
            NowUnixMilliseconds = 1_722_700_000_000,
            DestinationMode = RestoreDestinationMode.InPlace,
            ExistingDestination = ExistingDestinationPolicy.Fail,
        }, CancellationToken.None);
    }
}
