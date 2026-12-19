using FallbackPlan.Repository.Crypto;

namespace FallbackPlan.Repository.Tests.Crypto;

/// <summary>
/// A passphrase that does not reproduce a repository's keys is said in one
/// whole sentence, whether or not a cause is kept beneath it (NFR-UX-002,
/// ADR-0031 Amendment 64). That a wrong passphrase and an altered descriptor
/// are told apart by nothing is held by <see cref="WriteOnlyDerivationTests"/>.
/// </summary>
[TestClass]
public sealed class KeyUnwrapSentenceTests
{
    private const string Said =
        "The passphrase does not reproduce this repository's keys. Either the passphrase is wrong or the descriptor "
        + "has been altered; the two are deliberately indistinguishable (specification 03 §9.3).";

    [TestMethod]
    public void AKeyThatWillNotUnwrap_IsOneSentence_WithOrWithoutItsCause()
    {
        Assert.AreEqual(Said, new KeyUnwrapFailedException().Message);
        Assert.AreEqual(Said, new KeyUnwrapFailedException(new InvalidOperationException("kept beneath")).Message);
    }
}
