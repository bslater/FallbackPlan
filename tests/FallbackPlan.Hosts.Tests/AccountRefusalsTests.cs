using FallbackPlan.Agent;
using FallbackPlan.Api;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// Why the service refuses an account operation is a whole sentence of its
/// own for each outcome the account store gives (NFR-UX-002, ADR-0031
/// Amendment 14).
/// </summary>
/// <remarks>
/// A wrong password and a throttled one are refused in the same words, so
/// the answer says nothing a guesser could use. Who may manage accounts, and
/// that the owner cannot be removed, are held where the store decides them,
/// in <see cref="UserStoreTests"/> and <see cref="AuthenticationGateTests"/>;
/// this class does not establish FR-USR-004 or FR-USR-005.
/// </remarks>
[TestClass]
public sealed class AccountRefusalsTests
{
    [TestMethod]
    public void EachOutcome_IsRefusedInASentenceOfItsOwn_UnderTheReasonItIs()
    {
        AssertRefusal(UserStoreOutcome.NoSuchUser, ServiceErrorReason.NotFound, "No account by that name.");
        AssertRefusal(
            UserStoreOutcome.NameTaken, ServiceErrorReason.Refused, "An account by that name already exists.");
        AssertRefusal(
            UserStoreOutcome.NameRefused,
            ServiceErrorReason.InvalidArgument,
            $"An account name must be 1 to {UserStore.MaximumNameLength} characters with no spaces and no control "
            + "characters — one that could carry a line break could forge a log line.");
        AssertRefusal(
            UserStoreOutcome.PasswordRefused,
            ServiceErrorReason.InvalidArgument,
            $"A password must be at least {UserStore.MinimumPasswordLength} characters, with an uppercase letter, "
            + "two digits and a special character.");
        AssertRefusal(
            UserStoreOutcome.OwnerIsPermanent,
            ServiceErrorReason.Refused,
            "The owner cannot be removed (FR-USR-004) — an installation with no permanent account would have nobody "
            + "who could not be locked out of it.");
        AssertRefusal(
            UserStoreOutcome.NotPermitted, ServiceErrorReason.Refused, "Only the owner may manage accounts (FR-USR-004).");
        AssertRefusal(UserStoreOutcome.Ok, ServiceErrorReason.Refused, "The account operation was refused.");
    }

    [TestMethod]
    public void AWrongPasswordAndAThrottledOne_AreRefusedInTheSameWords()
    {
        AssertRefusal(UserStoreOutcome.WrongPassword, ServiceErrorReason.Refused, "That password was not accepted.");
        AssertRefusal(UserStoreOutcome.Throttled, ServiceErrorReason.Refused, "That password was not accepted.");
    }

    private static void AssertRefusal(UserStoreOutcome outcome, ServiceErrorReason reason, string message)
    {
        var refusal = AuthenticatingService.Refusal(outcome);
        Assert.AreEqual(reason, refusal.Reason, outcome.ToString());
        Assert.AreEqual(message, refusal.Message, outcome.ToString());
    }
}
