using FallbackPlan.Domain;

namespace FallbackPlan.Application.Tests;

/// <summary>
/// What is wrong with an installation's email and with a destination's
/// address is one whole sentence for each defect (NFR-UX-002, ADR-0031
/// Amendment 25).
/// </summary>
/// <remarks>
/// Each defect was a literal, some built from two; each is now a resource of
/// the application project's own, and a sentence two kinds of store share is
/// one resource. Which settings are refused, and that the configuration and
/// a store's provider agree on which addresses are, are held by the tests of
/// those behaviours.
/// </remarks>
[TestClass]
public sealed class EmailAndAddressDefectTests
{
    private string _directory = null!;

    private string ConfigPath => Path.Combine(_directory, "config.json");

    [TestInitialize]
    public void Initialize() => _directory = Directory.CreateTempSubdirectory("fp-defects-").FullName;

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_directory, recursive: true);

    private static EmailConfiguration Mail => new()
    {
        Server = "smtp.example.org",
        From = "backups@example.org",
        To = ["owner@example.org"],
        User = "backups@example.org",
        PasswordEnv = "FALLBACKPLAN_SMTP_PASSWORD",
    };

    private static DestinationConfiguration Bucket => new()
    {
        Id = new string('7', 32),
        Name = "cloud",
        Kind = DestinationKind.S3,
        Endpoint = "https://objects.example.net",
        Bucket = "family-backups",
        Region = "eu-test-1",
        Prefix = "site-a",
    };

    private static DestinationConfiguration Container => new()
    {
        Id = new string('8', 32),
        Name = "container",
        Kind = DestinationKind.AzureBlob,
        Account = "familybackups",
        Container = "site-a",
    };

    [TestMethod]
    public void EachOfAnEmailsDefects_IsOneSentence()
    {
        AssertEmailRefused(Mail with { Server = " " }, "'server' names no SMTP server.");
        AssertEmailRefused(
            Mail with { Security = "ssl" },
            "'security' is 'ssl', which this build does not send with; it is 'starttls' or 'tls', "
            + "because mail is never sent in clear.");
        AssertEmailRefused(Mail with { Port = 0 }, "'port' is 0, which is not a TCP port (1 to 65535).");
        AssertEmailRefused(Mail with { From = "backups" }, "'from' is 'backups', which is not a mail address.");
        AssertEmailRefused(Mail with { To = [] }, "'to' names no recipient.");
        AssertEmailRefused(
            Mail with { To = ["owner@example.org", "deputy"] }, "'to' names 'deputy', which is not a mail address.");
        AssertEmailRefused(
            Mail with { PasswordEnv = null },
            "'user' is named but 'password_env' is not; the password is read from the environment variable "
            + "'password_env' names, never from this file.");
        AssertEmailRefused(
            Mail with { User = null },
            "'password_env' is named but 'user' is not; a password is for signing in as an account.");
        AssertEmailRefused(
            Mail with { PasswordEnv = "1PASSWORD" },
            "'password_env' is '1PASSWORD', which is not an environment variable name "
            + "(letters, digits and '_', not starting with a digit).");
    }

    [TestMethod]
    public void EachOfAPathsAndAPeersDefects_IsOneSentence()
    {
        var folder = new DestinationConfiguration
        {
            Id = new string('5', 32), Name = "folder", Kind = DestinationKind.LocalPath, Path = "/backups",
        };
        var peer = new DestinationConfiguration
        {
            Id = new string('6', 32), Name = "peer", Kind = DestinationKind.Peer,
            Fingerprint = "short", Endpoint = "peer.example.net:7443",
        };

        Assert.IsNull(folder.AddressDefect);
        Assert.AreEqual("no path is declared.", (folder with { Path = null }).AddressDefect);
        Assert.AreEqual(
            "path 'relative/backups' is relative; a destination must name an absolute path.",
            (folder with { Path = "relative/backups" }).AddressDefect);
        Assert.AreEqual("no fingerprint or endpoint is declared.", (peer with { Fingerprint = null }).AddressDefect);
        Assert.AreEqual(
            "fingerprint 'short' is not 26 characters of base32 — copy it from the peer's `pairings` output.",
            peer.AddressDefect);
    }

    [TestMethod]
    public void EachOfABucketsDefects_IsOneSentence()
    {
        Assert.IsNull(Bucket.AddressDefect);
        Assert.AreEqual("no endpoint or bucket is declared.", (Bucket with { Bucket = null }).AddressDefect);
        Assert.AreEqual(
            "endpoint 'https://objects.example.net/backups' is not a base URL — give a scheme, a host and, where it "
            + "is not the scheme's own, a port, such as https://objects.example.net.",
            (Bucket with { Endpoint = "https://objects.example.net/backups" }).AddressDefect);
        Assert.AreEqual(
            "endpoint 'http://objects.example.net' is not https; only a store on this machine is spoken to in clear.",
            (Bucket with { Endpoint = "http://objects.example.net" }).AddressDefect);
        Assert.AreEqual(
            "'Family' is not a bucket name: 3 to 63 lowercase letters, digits, dots and hyphens, "
            + "starting and ending with a letter or a digit.",
            (Bucket with { Bucket = "Family" }).AddressDefect);
        Assert.AreEqual(
            "'family--x-s3' is a directory bucket, which lists its objects out of key order and cannot resume a "
            + "listing after a key; use a general purpose bucket for this destination.",
            (Bucket with { Bucket = "family--x-s3" }).AddressDefect);
        Assert.AreEqual(
            "'EU' is not a region: lowercase letters, digits and hyphens, such as us-east-1.",
            (Bucket with { Region = "EU" }).AddressDefect);
        Assert.AreEqual(
            "'.site' is not a prefix: folders of lowercase letters, digits, dots, underscores and hyphens, "
            + "separated by '/', none starting with a dot.",
            (Bucket with { Prefix = ".site" }).AddressDefect);
    }

    [TestMethod]
    public void EachOfAContainersDefects_IsOneSentence()
    {
        Assert.IsNull(Container.AddressDefect);
        Assert.AreEqual("no account or container is declared.", (Container with { Account = null }).AddressDefect);
        Assert.AreEqual(
            "'Family' is not a storage account name: 3 to 24 lowercase letters and digits.",
            (Container with { Account = "Family" }).AddressDefect);
        Assert.AreEqual(
            "endpoint 'https://blob.example.net/other' is not the account's blob endpoint — give a scheme, a host "
            + "and, where it is not the scheme's own, a port, and at most the account's name as its path.",
            (Container with { Endpoint = "https://blob.example.net/other" }).AddressDefect);
        Assert.AreEqual(
            "endpoint 'http://blob.example.net' is not https; only a store on this machine is spoken to in clear.",
            (Container with { Endpoint = "http://blob.example.net" }).AddressDefect);
        Assert.AreEqual(
            "'site--a' is not a container name: 3 to 63 lowercase letters, digits and hyphens, starting "
            + "with a letter or a digit, with no two hyphens together and none at the end.",
            (Container with { Container = "site--a" }).AddressDefect);
        Assert.AreEqual(
            "'.site' is not a prefix: folders of lowercase letters, digits, dots, underscores and hyphens, "
            + "separated by '/', none starting with a dot.",
            (Container with { Prefix = ".site" }).AddressDefect);
    }

    private void AssertEmailRefused(EmailConfiguration email, string defect)
    {
        var refusal = Assert.ThrowsExactly<ClientStateException>(() =>
            new ClientConfiguration { SchemaVersion = ClientConfiguration.CurrentSchemaVersion, Email = email }
                .Save(ConfigPath));
        Assert.AreEqual($"'{ConfigPath}' declares an email this build cannot send with: {defect}", refusal.Message);
    }
}
