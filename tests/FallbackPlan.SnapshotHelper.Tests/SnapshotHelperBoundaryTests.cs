using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using FallbackPlan.Agent;
using FallbackPlan.Filesystem.Local;
using FallbackPlan.TestSupport;

namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// The snapshot helper's boundary (ADR-0072 Amendment 3; FR-SNP-017): a
/// Unix socket or a named pipe whose callers the operating system names. The
/// helper admits the account it was started naming, and root or the
/// administrators, and refuses everyone else by that identity before reading
/// what they ask. Its protocol is its own and small: a request that is
/// malformed, oversized, of another version, or not sent at all is refused,
/// the connection closed, and the helper goes on serving.
/// </summary>
[TestClass]
public sealed class SnapshotHelperBoundaryTests
{
    [TestMethod]
    [UnprivilegedPlatformCondition(
        TestPlatforms.Any, "root and an administrator are admitted by design, so a refusal is seen only from an account that is neither")]
    public async Task AnAccountNotAdmitted_IsRefusedByWhoTheSystemSaysItIs_AndNothingIsTaken()
    {
        await using var helper = await RunningHelper.StartAsync(admit: Self.Another);
        var volume = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "vol"));

        var answer = await helper.Client().AskAsync(new HelperMessage.Take(volume), CancellationToken.None);

        Assert.IsInstanceOfType<HelperMessage.Refused>(answer, out var refused);
        Assert.Contains("does not admit", refused.Reason, StringComparison.Ordinal);
        Assert.Contains(Self.Account, refused.Reason, StringComparison.Ordinal);
        Assert.IsEmpty(helper.Mechanism.Taken);
        Assert.AreEqual(0, helper.Volumes.Described, "a caller not admitted has nothing probed for it");
    }

    [TestMethod]
    [UnprivilegedPlatformCondition(
        TestPlatforms.Any, "root and an administrator are admitted by design, so a refusal is seen only from an account that is neither")]
    public async Task AnAccountNotAdmitted_IsNotToldWhatTheHelperTakes()
    {
        await using var helper = await RunningHelper.StartAsync(admit: Self.Another);

        var answer = await helper.Client().AskAsync(new HelperMessage.Describe("btrfs"), CancellationToken.None);

        Assert.IsInstanceOfType<HelperMessage.Refused>(answer, out var refused);
        Assert.Contains("does not admit", refused.Reason, StringComparison.Ordinal);
    }

    [TestMethod]
    public void Admission_TheNamedAccountAndAPrivilegedOneAreAdmitted_AndNoOther()
    {
        Assert.IsTrue(Admission.Admits("1000", new PeerAccount("1000", Privileged: false)), "the account named");
        Assert.IsTrue(Admission.Admits("1000", new PeerAccount("0", Privileged: true)), "root, or an administrator");
        Assert.IsFalse(Admission.Admits("1000", new PeerAccount("1001", Privileged: false)), "anyone else");
        Assert.IsFalse(Admission.Admits("1000", new PeerAccount("10000", Privileged: false)), "an account the named one prefixes");
        Assert.IsFalse(Admission.Admits("1000", peer: null), "a caller the platform would not name");
    }

    [TestMethod]
    public void TheAgent_TakesForTheHelper_OnlyAPrivilegedAccountOrItself()
    {
        Assert.IsTrue(SnapshotHelperClient.MayBeTheHelper("0", helperPrivileged: true, self: "1000"), "root, or an administrator");
        Assert.IsTrue(SnapshotHelperClient.MayBeTheHelper("1000", helperPrivileged: false, self: "1000"), "itself");
        Assert.IsFalse(SnapshotHelperClient.MayBeTheHelper("1001", helperPrivileged: false, self: "1000"), "another account");
    }

    [TestMethod]
    public async Task AMalformedRequest_IsRefused_TheConnectionClosed_AndTheHelperServesTheNext()
    {
        await using var helper = await RunningHelper.StartAsync();
        var volume = helper.Volumes.Btrfs(Path.Combine(helper.Directory, "vol"));

        await using (var raw = await RunningHelper.ConnectRawAsync(helper.Address))
        {
            await raw.WriteAsync(Frame("not json at all"));
            await AssertRefusedThenClosedAsync(raw);
        }

        Assert.IsInstanceOfType<HelperMessage.Taken>(
            await helper.Client().AskAsync(new HelperMessage.Take(volume), CancellationToken.None));
    }

    [TestMethod]
    [DataRow("{\"version\":1,\"format\":\"/\"}", DisplayName = "a verb the helper has not got")]
    [DataRow("{\"version\":1,\"take\":\"/x\",\"device\":\"/dev/sda\"}", DisplayName = "a device named beside the path")]
    [DataRow("{\"version\":1,\"take\":\"/x\",\"take\":\"/y\"}", DisplayName = "one verb twice")]
    [DataRow("{\"version\":1,\"take\":\"/x\",\"release\":\"n\"}", DisplayName = "two verbs")]
    [DataRow("{\"version\":1,\"take\":{\"path\":\"/x\"}}", DisplayName = "a nested object")]
    [DataRow("{\"version\":1,\"take\":\"\"}", DisplayName = "an empty path")]
    [DataRow("{\"take\":\"/x\"}", DisplayName = "no version")]
    [DataRow("{\"version\":\"1\",\"take\":\"/x\"}", DisplayName = "a version that is not a number")]
    [DataRow("[1,2,3]", DisplayName = "not an object")]
    [DataRow("{\"version\":1,\"take\":\"/x\"} {}", DisplayName = "something after the object")]
    [DataRow("{\"version\":1,\"take\":\"\\ud800\"}", DisplayName = "half a surrogate pair")]
    [DataRow("{\"version\":1,\"take\":\"/x\\u0000\"}", DisplayName = "a path holding a NUL")]
    [DataRow("{\"version\":1,\"take\":true}", DisplayName = "a value neither a string nor a number")]
    [DataRow("{\"version\":1,\"taken\":\"n\",\"root\":\"/r\",\"base\":\"/b\"}", DisplayName = "an answer sent as a request")]
    [DataRow("{\"version\":1,\"describe\":\"ntfs\"}", DisplayName = "a description of a kind no volume offers")]
    [DataRow("{\"version\":1,\"describe\":\"btrfs\",\"take\":\"/x\"}", DisplayName = "a description beside a take")]
    [DataRow("{\"version\":1,\"takes\":\"btrfs\"}", DisplayName = "a description's answer sent as a request")]
    public async Task ARequestOutsideTheProtocol_IsRefused_AndTheConnectionClosed(string request)
    {
        await using var helper = await RunningHelper.StartAsync();

        await using var raw = await RunningHelper.ConnectRawAsync(helper.Address);
        await raw.WriteAsync(Frame(request));

        await AssertRefusedThenClosedAsync(raw);
        Assert.IsEmpty(helper.Mechanism.Taken);
    }

    [TestMethod]
    public async Task ARequestOfAnotherVersion_IsRefusedNamingTheVersionTheHelperSpeaks()
    {
        await using var helper = await RunningHelper.StartAsync();

        await using var raw = await RunningHelper.ConnectRawAsync(helper.Address);
        await raw.WriteAsync(Frame("{\"version\":2,\"take\":\"/x\"}"));

        var refused = await AssertRefusedThenClosedAsync(raw);
        Assert.Contains("version 1", refused.Reason, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task AnOversizedRequest_IsRefusedUnread_AndTheConnectionClosed()
    {
        await using var helper = await RunningHelper.StartAsync();

        await using var raw = await RunningHelper.ConnectRawAsync(helper.Address);
        var length = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)SnapshotHelperProtocol.MaximumFrameBytes + 1);
        await raw.WriteAsync(length);

        await AssertRefusedThenClosedAsync(raw);
    }

    [TestMethod]
    public async Task ARequestCutShort_ClosesTheConnection()
    {
        await using var helper = await RunningHelper.StartAsync();

        await using var raw = await RunningHelper.ConnectRawAsync(helper.Address);
        await raw.WriteAsync(Frame("{\"version\":1,\"take\":\"/x\"}").AsMemory(0, 9));
        if (raw is System.Net.Sockets.NetworkStream socket)
        {
            socket.Socket.Shutdown(System.Net.Sockets.SocketShutdown.Send);
        }

        await AssertClosedWithinAsync(raw, TimeSpan.FromSeconds(20));
    }

    [TestMethod]
    public async Task ACallerThatAsksNothing_IsCutOffOnceItsTimeToAskHasPassed_AndNotBefore()
    {
        // The time to ask is kept by the helper's clock, so that a runner slow
        // enough to take seconds over a connection cannot run it out early or
        // late; only the clock's steps decide when it has passed.
        var time = new SteppedTime(new DateTimeOffset(2026, 12, 15, 9, 0, 0, TimeSpan.Zero));
        var toAsk = TimeSpan.FromSeconds(90);
        await using var helper = await RunningHelper.StartAsync(configure: options => options with
        {
            Time = time,
            RequestWithin = toAsk,
            SweepEvery = TimeSpan.FromDays(1),
        });

        await using var raw = await RunningHelper.ConnectRawAsync(helper.Address);
        await time.SetToFireAsync(toAsk).WaitAsync(TimeSpan.FromSeconds(60));
        var read = raw.ReadAsync(new byte[64]).AsTask();

        time.Advance(toAsk - TimeSpan.FromTicks(1));
        Assert.AreNotSame(read, await Task.WhenAny(read, Task.Delay(TimeSpan.FromMilliseconds(500))), "the caller was cut off before its time");

        time.Advance(TimeSpan.FromTicks(1));
        try
        {
            Assert.AreEqual(0, await read.WaitAsync(TimeSpan.FromSeconds(60)));
        }
        catch (IOException)
        {
            // A pipe its server has closed may say so as a failed read.
        }
    }

    [TestMethod]
    public async Task ASecondHelperAtAnAddressAnotherListensAt_RefusesToStart_AndTheFirstStillAnswers()
    {
        await using var first = await RunningHelper.StartAsync();
        var volume = first.Volumes.Btrfs(Path.Combine(first.Directory, "vol"));

        await Assert.ThrowsExactlyAsync<IOException>(async () =>
            await SnapshotHelperServer.StartAsync(new SnapshotHelperOptions(first.Address, Self.Account), CancellationToken.None));

        Assert.IsInstanceOfType<HelperMessage.Taken>(
            await first.Client().AskAsync(new HelperMessage.Take(volume), CancellationToken.None));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a socket a killed helper left is a file")]
    [UnsupportedOSPlatform("windows")]
    public async Task WhatAKilledHelperLeftAtItsSocket_IsReplaced_AndTheHelperListens()
    {
        var directory = RunningHelper.ShortDirectory();
        var address = RunningHelper.AddressFor(directory);
        Directory.CreateDirectory(address);
        File.SetUnixFileMode(address, (UnixFileMode)0b111_101_101);

        // The runtime removes a socket's file as it closes one, so what a
        // killed helper leaves is stood in for by a file nobody listens on.
        await File.WriteAllTextAsync(SnapshotHelperAddress.SocketIn(address), string.Empty);
        try
        {
            await using var server = await SnapshotHelperServer.StartAsync(new SnapshotHelperOptions(address, Self.Account), CancellationToken.None);

            Assert.IsInstanceOfType<HelperMessage.Refused>(
                await new SnapshotHelperClient(address).AskAsync(new HelperMessage.Release("nothing-held"), CancellationToken.None));
        }
        finally
        {
            Directory.Delete(address, recursive: true);
        }
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a socket's permissions are its file's")]
    [UnsupportedOSPlatform("windows")]
    public async Task TheSocket_IsItsOwnersAlone_InAFolderOnlyItsOwnerWrites()
    {
        await using var helper = await RunningHelper.StartAsync();

        Assert.AreEqual(
            UnixFileMode.UserRead | UnixFileMode.UserWrite,
            File.GetUnixFileMode(SnapshotHelperAddress.SocketIn(helper.Address)));
        Assert.AreEqual(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute,
            File.GetUnixFileMode(helper.Address));
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Posix, "a socket's folder is a file system's")]
    [UnsupportedOSPlatform("windows")]
    public async Task AnAddressInAFolderOthersMayWrite_OrALink_IsRefusedAtStart_AndNotRepaired()
    {
        var directory = RunningHelper.ShortDirectory();
        Directory.CreateDirectory(directory);
        var open = Path.Combine(directory, "open");
        Directory.CreateDirectory(open);
        File.SetUnixFileMode(open, (UnixFileMode)0b111_111_111);
        var link = Path.Combine(directory, "link");
        Directory.CreateSymbolicLink(link, open);
        try
        {
            await Assert.ThrowsExactlyAsync<IOException>(async () =>
                await SnapshotHelperServer.StartAsync(new SnapshotHelperOptions(open, Self.Account), CancellationToken.None));
            await Assert.ThrowsExactlyAsync<IOException>(async () =>
                await SnapshotHelperServer.StartAsync(new SnapshotHelperOptions(link, Self.Account), CancellationToken.None));

            Assert.AreEqual((UnixFileMode)0b111_111_111, File.GetUnixFileMode(open), "refused, never repaired");
            Assert.IsFalse(File.Exists(SnapshotHelperAddress.SocketIn(open)));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    [PlatformCondition(TestPlatforms.Windows, "a named pipe's access list is Windows'")]
    [SupportedOSPlatform("windows")]
    public void ThePipe_AdmitsTheHelpersAccountTheNamedOneAndTheAdministrators_AndRefusesTheNetwork()
    {
        var helperAccount = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var agent = new SecurityIdentifier("S-1-5-80-3141592653-5897932384-6264338327-9502884197-1693993751");

        var rules = HelperPipeSecurity.For(helperAccount, agent)
            .GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<PipeAccessRule>()
            .ToList();

        Assert.IsTrue(rules.Any(rule => Is(rule, helperAccount, AccessControlType.Allow) && rule.PipeAccessRights.HasFlag(PipeAccessRights.FullControl)));
        Assert.IsTrue(rules.Any(rule => Is(rule, agent, AccessControlType.Allow) && rule.PipeAccessRights.HasFlag(PipeAccessRights.ReadWrite)));
        Assert.IsTrue(rules.Any(rule => Is(rule, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), AccessControlType.Allow)));
        Assert.IsTrue(rules.Any(rule => Is(rule, new SecurityIdentifier(WellKnownSidType.NetworkSid, null), AccessControlType.Deny)));
        Assert.HasCount(4, rules, "and nobody else is named");
    }

    [TestMethod]
    public async Task TheProtocol_ReadsBackEveryMessageItWrites()
    {
        HelperMessage[] messages =
        [
            new HelperMessage.Take("/home/me"),
            new HelperMessage.Release("fallbackplan-20261210T000000Z-0badf00d"),
            new HelperMessage.Taken("n", @"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy3\", @"C:\"),
            new HelperMessage.Released("n"),
            new HelperMessage.Refused("this root is on ext4 with no volume manager; captures will be live"),
            new HelperMessage.Describe("vss"),
            new HelperMessage.Takes("btrfs"),
        ];

        foreach (var message in messages)
        {
            using var stream = new MemoryStream();
            await SnapshotHelperProtocol.WriteAsync(stream, message, CancellationToken.None);
            stream.Position = 0;
            var read = message is HelperMessage.Take or HelperMessage.Release or HelperMessage.Describe
                ? await SnapshotHelperProtocol.ReadRequestAsync(stream, CancellationToken.None)
                : await SnapshotHelperProtocol.ReadAnswerAsync(stream, CancellationToken.None);

            Assert.AreEqual(message, read);
            Assert.IsNull(await SnapshotHelperProtocol.ReadAnswerAsync(stream, CancellationToken.None), "and nothing after it");
        }
    }

    [TestMethod]
    [DataRow("{\"version\":1,\"describe\":\"ntfs\"}", true, DisplayName = "a description of a filesystem")]
    [DataRow("{\"version\":1,\"describe\":\"BTRFS\"}", true, DisplayName = "a description of a kind in another case")]
    [DataRow("{\"version\":1,\"takes\":\"ext4\"}", false, DisplayName = "an answer of a kind no offer names")]
    public async Task AKindNoOfferNames_IsOutsideTheProtocol_AskedOrAnswered(string json, bool request)
    {
        var body = Encoding.UTF8.GetBytes(json);
        if (request)
        {
            var refused = Assert.ThrowsExactly<HelperProtocolException>(() => SnapshotHelperProtocol.DecodeRequest(body));
            Assert.Contains("names no kind of volume snapshot", refused.Message, StringComparison.Ordinal);
            return;
        }

        using var stream = new MemoryStream(Frame(json));
        await Assert.ThrowsExactlyAsync<HelperProtocolException>(
            async () => await SnapshotHelperProtocol.ReadAnswerAsync(stream, CancellationToken.None));
    }

    [SupportedOSPlatform("windows")]
    private static bool Is(PipeAccessRule rule, SecurityIdentifier who, AccessControlType type) =>
        rule.IdentityReference.Equals(who) && rule.AccessControlType == type;

    private static byte[] Frame(string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)body.Length);
        body.CopyTo(frame, 4);
        return frame;
    }

    private static async Task<HelperMessage.Refused> AssertRefusedThenClosedAsync(Stream raw)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var answer = await SnapshotHelperProtocol.ReadAnswerAsync(raw, timeout.Token);
        Assert.IsInstanceOfType<HelperMessage.Refused>(answer, out var refused);
        await AssertClosedWithinAsync(raw, TimeSpan.FromSeconds(20));
        return refused;
    }

    private static async Task AssertClosedWithinAsync(Stream raw, TimeSpan within)
    {
        using var timeout = new CancellationTokenSource(within);
        var buffer = new byte[64];
        while (true)
        {
            int read;
            try
            {
                read = await raw.ReadAsync(buffer, timeout.Token);
            }
            catch (IOException)
            {
                return;
            }

            if (read == 0)
            {
                return;
            }
        }
    }
}
