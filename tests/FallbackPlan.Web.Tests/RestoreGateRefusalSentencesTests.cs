using System.Security.Cryptography;
using FallbackPlan.Api;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Repository.Crypto;

namespace FallbackPlan.Web.Tests;

/// <summary>
/// What the console's passphrase gate says when it mints nothing, each case
/// read whole (FR-WOR-007, ADR-0089; NFR-UX-002, ADR-0031 Amendment 69): a
/// recipient key the service publishes that is not one, facts a set or an
/// archive is listed with that do not parse or do not fit, parameters the
/// console will not derive under, nothing to judge, and a passphrase that
/// opens nothing. A refused log level is read as the console's host says it.
/// </summary>
[TestClass]
public sealed class RestoreGateRefusalSentencesTests
{
    private const string Right = "the right passphrase!!";

    private const string RepositoryId = "0123456789abcdef0123456789abcdef";

    private static readonly Argon2Parameters Cheap = new() { MemoryKiB = 64, Iterations = 1, Parallelism = 1 };

    private static string RecipientHex() =>
        Convert.ToHexStringLower(ContentSealing.PublicKeyOf(RandomNumberGenerator.GetBytes(32)));

    private static (string Salt, string SealingPublicKey) Facts(string passphraseText)
    {
        var salt = RandomNumberGenerator.GetBytes(KekDerivation.SaltLength);
        using var passphrase = Passphrase.Create(passphraseText);
        using var authority = WriteOnlyDerivation.Derive(passphrase, Cheap, salt, KdfValidationMode.OpenRepository);
        return (Convert.ToHexStringLower(salt), Convert.ToHexStringLower(authority.Credential.SealingPublicKey));
    }

    private static ServiceDescriptionResult Description(string recipientHex) =>
        new("1.56", "test", "vm", "/state", false, 0, RestoreGrantRecipient: recipientHex);

    private static BackupSetDescriptor Set(string salt, string sealingPublicKey, Argon2Parameters parameters) =>
        new(
            new string('a', 32), "docs", "/src", null, [], [], ["vault"],
            KdfSalt: salt, KdfMemoryKib: parameters.MemoryKiB, KdfIterations: parameters.Iterations,
            KdfParallelism: parameters.Parallelism, SealingPublicKey: sealingPublicKey);

    private static DiscoveredArchiveDescriptor Archive(string salt, string sealingPublicKey) =>
        new(
            RepositoryId, 2, 1_700_000_000_000, "fallbackplan-agent/0.1",
            salt, Cheap.MemoryKiB, Cheap.Iterations, Cheap.Parallelism, sealingPublicKey,
            SnapshotObjects: 3, HighestPublicationSequence: 12, OwnedBySet: null, SameInstallation: false);

    [TestMethod]
    public void AnUnusableRecipientKey_IsNamed_WithTheRecordEachCeremonyAnswersTo()
    {
        const string Unusable = "abcd";
        var facts = Facts(Right);
        Assert.AreEqual(
            "The service's grant-recipient key is not a usable 32-byte hex key — restart the service and try again (ADR-0042).",
            ConsoleRestoreGate.BuildRestoreGrants(Description(Unusable), [], Right).Detail);
        Assert.AreEqual(
            "The service's grant-recipient key is not a usable 32-byte hex key — restart the service and try again (ADR-0042).",
            ConsoleRestoreGate.BuildAdoptEnvelope(Archive(facts.Salt, facts.SealingPublicKey), Right, Unusable).Detail);
        Assert.AreEqual(
            "The service's grant-recipient key is not a usable 32-byte hex key — restart the service and try again (ADR-0044).",
            ConsoleRestoreGate.BuildInstallationSetup(Right, Unusable).Detail);
        Assert.AreEqual(
            "The service's grant-recipient key is not a usable 32-byte hex key — restart the service and try again (ADR-0091, ADR-0093).",
            ConsoleRestoreGate.SealDestinationCredential("vault", "sas", null, "a secret", Unusable).Detail);
    }

    [TestMethod]
    public void NothingToJudge_IsSaidForWhatTheGrantsWereFor()
    {
        var description = Description(RecipientHex());
        Assert.AreEqual(
            "No backup set has anything to unlock yet.",
            ConsoleRestoreGate.BuildRestoreGrants(description, [], Right).Detail);
        Assert.AreEqual(
            "No backup set has an archive yet, so there is nothing to apply retention to.",
            ConsoleRestoreGate.BuildReclaimGrants(description, [], Right).Detail);
    }

    [TestMethod]
    public void ASetsFacts_ThatDoNotParseOrDoNotFit_AreNamedWithTheSet()
    {
        var description = Description(RecipientHex());
        var facts = Facts(Right);
        Assert.AreEqual(
            "Set 'docs' was listed with derivation facts that do not parse.",
            ConsoleRestoreGate.BuildRestoreGrants(description, [Set("not hex", facts.SealingPublicKey, Cheap)], Right).Detail);
        Assert.AreEqual(
            "Set 'docs' was listed with a salt of 8 bytes; 16 are expected.",
            ConsoleRestoreGate.BuildRestoreGrants(description, [Set("0011223344556677", facts.SealingPublicKey, Cheap)], Right).Detail);
        var refused = ConsoleRestoreGate.BuildRestoreGrants(
            description, [Set(facts.Salt, facts.SealingPublicKey, new Argon2Parameters { MemoryKiB = 1, Iterations = 1, Parallelism = 1 })], Right);
        Assert.AreEqual(ConsoleRestoreGate.GateOutcome.Unavailable, refused.Outcome, refused.Detail);
        Assert.StartsWith(
            "Set 'docs' was listed with derivation parameters this console will not use: ", refused.Detail, StringComparison.Ordinal);
        Assert.AreEqual(
            "That passphrase does not open any backup set here — it does not reproduce a sealing key the service publishes. Nothing was sent.",
            ConsoleRestoreGate.BuildRestoreGrants(description, [Set(facts.Salt, facts.SealingPublicKey, Cheap)], "another passphrase").Detail);
    }

    [TestMethod]
    public void AnArchivesFacts_ThatDoNotParseOrDoNotFit_AreNamedWithTheArchive()
    {
        var recipient = RecipientHex();
        var facts = Facts(Right);
        Assert.AreEqual(
            $"Archive '{RepositoryId}' was listed with derivation facts that do not parse — run discovery again.",
            ConsoleRestoreGate.BuildAdoptEnvelope(Archive("not hex", facts.SealingPublicKey), Right, recipient).Detail);
        Assert.AreEqual(
            $"Archive '{RepositoryId}' was listed with a salt of 8 bytes; 16 are expected.",
            ConsoleRestoreGate.BuildAdoptEnvelope(Archive("0011223344556677", facts.SealingPublicKey), Right, recipient).Detail);
        Assert.AreEqual(
            "The passphrase does not reproduce this archive's sealing key — it is not the passphrase this backup was written with. Nothing was sent.",
            ConsoleRestoreGate.BuildAdoptEnvelope(Archive(facts.Salt, facts.SealingPublicKey), "another passphrase", recipient).Detail);
    }

    [TestMethod]
    public async Task ALogLevelTheFlagNames_ThatIsNotOne_IsRefusedWhole()
    {
        var state = Path.Combine(Path.GetTempPath(), "fbp-web-level", Guid.NewGuid().ToString("n")[..12]);
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exit = await WebConsoleHost.RunAsync(["--state", state, "--log-level", "loud"], output, error);

        Assert.AreEqual(1, exit);
        Assert.AreEqual(
            "error: --log-level 'loud' is not a log level — the levels are trace, debug, information, warning, error, critical, none.",
            error.ToString().Trim());
    }
}
