using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Repository.Index;
using FallbackPlan.Repository.Index.Journal;
using FallbackPlan.Storage.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.Repository.Tests.Index;

/// <summary>
/// A read of the journal verifies each record's signature at the generation
/// its framing was sealed at before any other, and derives each generation's
/// signing key once a read (ADR-0246; FR-GC-003, FR-GC-008). It accepts and
/// refuses exactly the records a descent from the current generation does.
/// </summary>
/// <remarks>
/// <para>
/// A journal record's signature names no generation (specification 08 §2
/// key 6), so a reader descends from the repository's current generation
/// and accepts the first that verifies. Every record written before a key
/// rotation was tried, and its key derived, at each generation above its
/// own first. The framing it is sealed in does name a generation, the one
/// its metadata key was derived at, and a writer signs at the same one.
/// </para>
/// <para>
/// Which generation is tried first changes what a read costs, not what it
/// accepts, so the suite counts the verifications tried and the keys
/// derived. A signature made at another generation than its sealing is
/// still found, and a generation above the current one is still never
/// tried, whatever the framing says.
/// </para>
/// </remarks>
[TestClass]
public sealed class JournalSignatureCheckTests : IDisposable
{
    private static readonly RepositoryId Repo =
        RepositoryId.FromBytes(Convert.FromHexString("0102030405060708090a0b0c0d0e0f10"));

    private static readonly WriterId Writer =
        WriterId.FromBytes(Convert.FromHexString("a0a1a2a3a4a5a6a7a8a9aaabacadaeaf"));

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "fbp-journal-signatures", Guid.NewGuid().ToString("n"));

    private readonly RepositoryWriteCredential _credential = TestAuthority.Shared.Credential.Clone();

    [TestMethod]
    public void ARecordSealedBeforeThreeRotations_IsVerifiedAtItsOwnGeneration_First()
    {
        var (signedBytes, signature) = Signed(sequence: 1, generation: 0);
        using var check = new JournalSignatureCheck(_credential, maxGeneration: 3);

        Assert.AreEqual(0u, check.Verify(signedBytes, signature, sealedAt: KeyGeneration.Zero));
        Assert.AreEqual(1, check.Attempts, "the generation it was sealed at verifies at the first try");
        Assert.AreEqual(1, check.KeysDerived);
    }

    [TestMethod]
    public void ASignatureMadeAtAnotherGenerationThanItsSealing_IsStillFound_ByDescent()
    {
        var (signedBytes, signature) = Signed(sequence: 1, generation: 2);
        using var check = new JournalSignatureCheck(_credential, maxGeneration: 3);

        Assert.AreEqual(2u, check.Verify(signedBytes, signature, sealedAt: KeyGeneration.Zero));
        Assert.AreEqual(3, check.Attempts, "the sealing generation, then 3, then 2");
    }

    [TestMethod]
    public void AGenerationAboveTheCurrentOne_IsNeverTried_ThoughTheRecordWasSealedThere()
    {
        var (signedBytes, signature) = Signed(sequence: 1, generation: 4);
        using var check = new JournalSignatureCheck(_credential, maxGeneration: 3);

        Assert.IsNull(check.Verify(signedBytes, signature, sealedAt: new KeyGeneration(4)));
        Assert.AreEqual(4, check.Attempts, "3, 2, 1 and 0, and not 4");
    }

    [TestMethod]
    public void AForgedSignature_IsTriedOnceAtEachGeneration_AndVerifiesAtNone()
    {
        var (signedBytes, signature) = Signed(sequence: 1, generation: 1);
        signature[0] ^= 0x01;
        using var check = new JournalSignatureCheck(_credential, maxGeneration: 3);

        Assert.IsNull(check.Verify(signedBytes, signature, sealedAt: new KeyGeneration(1)));
        Assert.AreEqual(4, check.Attempts, "1 first, then 3, 2 and 0, the sealing generation not tried twice");
    }

    [TestMethod]
    public void EachGenerationsKey_IsDerivedOnceACheck_HoweverManyRecordsItVerifies()
    {
        using var check = new JournalSignatureCheck(_credential, maxGeneration: 3);
        for (var sequence = 1UL; sequence <= 5; sequence++)
        {
            var (signedBytes, signature) = Signed(sequence, generation: 0);
            Assert.AreEqual(0u, check.Verify(signedBytes, signature, sealedAt: KeyGeneration.Zero));
        }

        var (later, laterSignature) = Signed(sequence: 6, generation: 2);
        Assert.AreEqual(2u, check.Verify(later, laterSignature, sealedAt: new KeyGeneration(2)));

        Assert.AreEqual(6, check.Attempts, "one try a record");
        Assert.AreEqual(2, check.KeysDerived, "generation 0's key once, and generation 2's");
    }

    [TestMethod]
    public void DescentWithNoSealingGeneration_TriesFromTheCurrentGenerationDown()
    {
        var (signedBytes, signature) = Signed(sequence: 1, generation: 1);
        using var check = new JournalSignatureCheck(_credential, maxGeneration: 3);

        Assert.AreEqual(1u, check.Verify(signedBytes, signature, sealedAt: null));
        Assert.AreEqual(3, check.Attempts, "3, 2, then 1");
    }

    [TestMethod]
    public async Task AJournalReadThreeGenerationsOn_TriesEachRecordOnce_AndReadsWhatADescentReads()
    {
        var store = await PublishAsync(records: 20, generation: 0);

        using var reader = new JournalReader(store, Repo, _credential);
        var read = await reader.LoadAsync(3, CancellationToken.None);

        Assert.HasCount(20, read.Records);
        Assert.AreEqual(0, read.Unparseable);
        Assert.IsEmpty(read.Findings);
        Assert.AreEqual(20, reader.SignaturesTried, "each record verifies at the generation it was sealed at");
        Assert.AreEqual(1, reader.SigningKeysDerived, "generation 0's key, once for the read");
    }

    [TestMethod]
    public async Task ARecordSealedAboveTheCurrentGeneration_IsStillASignatureFinding()
    {
        var store = await PublishAsync(records: 3, generation: 4);

        using var reader = new JournalReader(store, Repo, _credential);
        var read = await reader.LoadAsync(3, CancellationToken.None);

        Assert.IsEmpty(read.Records);
        Assert.AreEqual(3, read.Unparseable);
        Assert.HasCount(3, read.Findings);
        Assert.IsTrue(read.Findings.All(finding => finding.Kind == DamageKind.SecurityFinding));
    }

    public void Dispose()
    {
        _credential.Dispose();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A test directory that will not delete is not a test failure.
        }
    }

    private (byte[] SignedBytes, byte[] Signature) Signed(ulong sequence, uint generation)
    {
        var record = new JournalRecord(
            JournalRecordKind.Audit, Writer, sequence, 1000, new JournalPayload.Audit(AuditAction.GcPass, "test", sequence));
        var signedBytes = JournalRecordCodec.EncodeForSigning(record);
        using var signer = RepositorySigner.Create(_credential, new KeyGeneration(generation));
        return (signedBytes, signer.Sign(signedBytes));
    }

    private async Task<LocalFileSystemObjectStore> PublishAsync(int records, uint generation)
    {
        var store = new LocalFileSystemObjectStore(Path.Combine(_root, "store"));
        var sequence = new WriterSequence(new FileSequenceStateStore(Path.Combine(_root, "state", "sequence.txt")));
        using var journal = new JournalPublisher(store, Repo, Writer, _credential, sequence);
        for (var record = 0; record < records; record++)
        {
            await journal.PublishAsync(
                JournalRecordKind.Audit,
                new JournalPayload.Audit(AuditAction.GcPass, "test", (ulong)record),
                1000,
                generation,
                CancellationToken.None);
        }

        return store;
    }
}
