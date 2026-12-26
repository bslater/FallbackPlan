using System.Globalization;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Status;

namespace FallbackPlan.Application.Tests;

/// <summary>
/// A set's warnings are said in their parts (NFR-UX-002, ADR-0238 Amendment
/// 8). A warning is said as the status is read, in the request's language,
/// and one saying why a destination is behind, unreachable, failing or not
/// served quotes the destination's detail, which keeps the language it was
/// said in. Each warning's parts say both apart, so a page reading it in
/// another language marks the quote with its own; joined, they are the
/// warning.
/// </summary>
[TestClass]
public sealed class SetWarningsLanguageTests
{
    private const string Refused = "⟦Ţĥé þééŕ ŕéƒûšéð.⟧";

    [TestMethod]
    public void AWarningQuotingADestinationsDetail_SaysItApart_InTheLanguageItWasKeptIn()
    {
        var status = InCulture("en-NZ", () => Derive(
            Destination("behind", DestinationSyncState.Behind, Refused, "qps-ploc"),
            Destination("away", DestinationSyncState.Unavailable, "The host did not answer.", "en"),
            Destination("failing", DestinationSyncState.Failed, Refused, "qps-ploc"),
            Destination("unserved", DestinationSyncState.NotSupported, Refused, "qps-ploc")));

        var parts = status.WarningParts!;
        Assert.HasCount(status.Warnings.Count, parts);
        CollectionAssert.AreEqual(
            new[] { new SaidPart("'behind' is behind: ", "en"), new SaidPart(Refused, "qps-ploc"), new SaidPart(".", "en") },
            Warning(status, "'behind'").ToArray());
        CollectionAssert.AreEqual(
            new[]
            {
                new SaidPart("'away' is unreachable: ", "en"), new SaidPart("The host did not answer.", "en"), new SaidPart(".", "en"),
            },
            Warning(status, "'away'").ToArray());
        Assert.AreEqual(new SaidPart(Refused, "qps-ploc"), Warning(status, "'failing'")[1]);
        Assert.AreEqual(new SaidPart(Refused, "qps-ploc"), Warning(status, "'unserved'")[1]);
    }

    [TestMethod]
    public void EachWarningsParts_JoinedAreTheWarning_AndOneQuotingNothingIsOnePartInTheRequestsLanguage()
    {
        var status = InCulture("qps-ploc", () => Derive(
            Destination("failing", DestinationSyncState.Failed, "The peer refused.", "en"),
            Destination("quiet", DestinationSyncState.Failed, detail: null, language: null),
            Destination("unserved", DestinationSyncState.NotSupported, detail: null, language: null)));

        Assert.HasCount(3, status.Warnings, string.Join(" | ", status.Warnings));
        for (var i = 0; i < status.Warnings.Count; i++)
        {
            Assert.AreEqual(status.Warnings[i], SaidPart.Joined(status.WarningParts![i]));
        }

        var quoting = status.WarningParts!.Single(parts => parts.Count > 1);
        Assert.AreEqual(new SaidPart("The peer refused.", "en"), quoting[1]);
        Assert.AreEqual("qps-ploc", quoting[0].Language, ignoreCase: true, CultureInfo.InvariantCulture);
        Assert.AreEqual("qps-ploc", quoting[2].Language, ignoreCase: true, CultureInfo.InvariantCulture);
        foreach (var whole in status.WarningParts!.Where(parts => parts.Count == 1))
        {
            Assert.AreEqual("qps-ploc", whole[0].Language, ignoreCase: true, CultureInfo.InvariantCulture, whole[0].Text);
        }
    }

    [TestMethod]
    public void ADetailKeptWithNoLanguage_IsQuotedWithNone()
    {
        var status = InCulture("en", () => Derive(
            Destination("failing", DestinationSyncState.Failed, "The peer refused.", language: null)));

        CollectionAssert.AreEqual(
            new[] { new SaidPart("'failing' is failing: ", "en"), new SaidPart("The peer refused.", null), new SaidPart(".", "en") },
            Warning(status, "'failing'").ToArray());
    }

    [TestMethod]
    public void TheSetsOwnWarnings_BeforeAnyDestinationIsRead_AreSaidInParts()
    {
        var never = InCulture("qps-ploc", () => StatusDeriver.Derive(new StatusInputs
        {
            LatestSnapshotAt = null, Destinations = [], DamageFindings = 0, RequiredObjectsMissing = false,
        }));
        var lost = InCulture("en", () => StatusDeriver.Derive(new StatusInputs
        {
            LatestSnapshotAt = 1_000, Destinations = [], DamageFindings = 0, RequiredObjectsMissing = true,
        }));
        var damaged = InCulture("en", () => StatusDeriver.Derive(new StatusInputs
        {
            LatestSnapshotAt = 1_000, LatestCaptureStatus = 2, Destinations = [], DamageFindings = 2,
            RequiredObjectsMissing = false,
        }));

        Assert.AreEqual("qps-ploc", Assert.ContainsSingle(Assert.ContainsSingle(never.WarningParts!)).Language, ignoreCase: true, CultureInfo.InvariantCulture);
        Assert.AreEqual(lost.Warnings[0], SaidPart.Joined(Assert.ContainsSingle(lost.WarningParts!)));
        Assert.HasCount(2, damaged.WarningParts!);
        Assert.AreEqual(damaged.Warnings[1], SaidPart.Joined(damaged.WarningParts![1]));
    }

    private static BackupSetStatus Derive(params DestinationStatusInput[] destinations) =>
        StatusDeriver.Derive(new StatusInputs
        {
            LatestSnapshotAt = 1_000,
            Destinations = destinations,
            DamageFindings = 0,
            RequiredObjectsMissing = false,
        });

    private static IReadOnlyList<SaidPart> Warning(BackupSetStatus status, string name)
    {
        var at = status.Warnings.ToList().FindIndex(warning => warning.StartsWith(name, StringComparison.Ordinal));
        Assert.IsGreaterThanOrEqualTo(0, at, $"no warning names {name}: {string.Join(" | ", status.Warnings)}");
        return status.WarningParts![at];
    }

    private static DestinationStatusInput Destination(
        string name, DestinationSyncState sync, string? detail, string? language) => new()
        {
            Name = name,
            Kind = DestinationKind.S3,
            Sync = sync,
            Domain = FailureDomain.Independent,
            Detail = detail,
            DetailLanguage = language,
        };

    private static T InCulture<T>(string name, Func<T> said)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(name);
            return said();
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
