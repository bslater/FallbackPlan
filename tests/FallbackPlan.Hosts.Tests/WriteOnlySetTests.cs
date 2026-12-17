using System.Security.Cryptography;
using FallbackPlan.Agent;
using FallbackPlan.Api;
using FallbackPlan.Domain.Configuration;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Crypto;
using FallbackPlan.Storage.Local;
using RestoreResult = FallbackPlan.Api.RestoreResult;

namespace FallbackPlan.Hosts.Tests;

/// <summary>
/// Write-only sets over the service (ADR-0042; FR-WOR-001..005, NFR-SEC-009
/// as amended, NFR-SEC-010): the provisioning ceremony creates a v2
/// repository in the set's metadata store from a sealed envelope — the
/// service never sees the passphrase — backups, browsing and planning run
/// passphrase-free, a grant-less restore degrades honestly instead of failing
/// the verbs, a sealed restore grant brings the bytes back identical, and
/// moving the metadata store to a fresh state directory is an adoption that
/// costs the passphrase exactly once.
/// <para>
/// Also FR-GC-008 (ADR-0055): a service holding only a write credential
/// cannot author a deletion, so applying retention takes a reclaim grant —
/// refused by name without one, accepted with it, and never needed for the
/// dry run, which authors nothing.
/// </para>
/// </summary>
[TestClass]
public sealed class WriteOnlySetTests : IDisposable
{
    private const string PassphraseText = "the one long passphrase of this drill";

    private readonly HostHarness _harness = new();
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(5));

    public void Dispose()
    {
        _timeout.Dispose();
        _harness.Dispose();
    }

    [TestMethod]
    public async Task ProvisioningADirectShipSet_CreatesItsMetadataStore_NeverAStagingArchive()
    {
        // A direct-ship set's local repository IS its metadata store at
        // <state>/sets/<id> (ADR-0046). Provisioning one write-only must
        // create THERE: a staging archive minted for a set that ships direct
        // is a bogus migration source and a false staging-retirable notice
        // waiting to happen.
        _harness.WriteConfiguration("every 1h");
        Directory.CreateDirectory(Path.Combine(_harness.StateDirectory, "vault"));

        await using var runtime = await StartWithoutPassphraseAsync(_harness.StateDirectory);
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<ServiceDescriptionResult>(
            await handler.ExecuteAsync(new DescribeServiceCommand(), _timeout.Token), out var description);

        var salt = RandomNumberGenerator.GetBytes(KekDerivation.SaltLength);
        Assert.IsInstanceOfType<ConfigurationChangeResult>(
            await handler.ExecuteAsync(
                new ProvisionWriteOnlySetCommand(
                    "docs", SealProvision(description.RestoreGrantRecipient!, PassphraseText, salt)),
                _timeout.Token));

        var metadata = Path.Combine(_harness.StateDirectory, "sets", _harness.DocsSetId);
        Assert.IsTrue(
            File.Exists(Path.Combine(metadata, RepositoryLifecycle.DescriptorKey.Value)),
            "the write-only repository of a direct-ship set is its metadata store");
        Assert.IsFalse(
            File.Exists(Path.Combine(_harness.RepositoryPath, RepositoryLifecycle.DescriptorKey.Value)),
            "no staging archive may be minted for a set that ships direct");
    }

    [TestMethod]
    public async Task ProvisioningASetWrittenBackToStagingByHand_CreatesItsMetadataStore_NeverAStagingArchive()
    {
        // What the file says of a set's shape is read by nothing the service
        // does with it (ADR-0233 §1), the ceremony included.
        _harness.WriteConfiguration("every 1h");
        await using var runtime = await StartWithoutPassphraseAsync(_harness.StateDirectory);
        _harness.WriteConfiguration("every 1h", directShip: false);
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<ServiceDescriptionResult>(
            await handler.ExecuteAsync(new DescribeServiceCommand(), _timeout.Token), out var description);

        var salt = RandomNumberGenerator.GetBytes(KekDerivation.SaltLength);
        Assert.IsInstanceOfType<ConfigurationChangeResult>(
            await handler.ExecuteAsync(
                new ProvisionWriteOnlySetCommand(
                    "docs", SealProvision(description.RestoreGrantRecipient!, PassphraseText, salt)),
                _timeout.Token), out var provisioned);

        Assert.IsTrue(File.Exists(Path.Combine(
            _harness.StateDirectory, "sets", _harness.DocsSetId, RepositoryLifecycle.DescriptorKey.Value)));
        Assert.IsFalse(File.Exists(Path.Combine(_harness.RepositoryPath, RepositoryLifecycle.DescriptorKey.Value)));
        Assert.IsTrue(
            provisioned.Lines.Any(line => line.Contains("metadata store", StringComparison.Ordinal)),
            string.Join(Environment.NewLine, provisioned.Lines));
    }

    [TestMethod]
    public async Task ReProvisioningADirectShipSet_AdoptsItsExistingMetadataStore()
    {
        // The adoption story a lost state directory needs (ADR-0042 §10),
        // routed by the set's shape: the existing v2 repository to prove
        // against lives in the metadata store, and the verb must read THAT
        // descriptor — not mis-detect adoption against an empty staging
        // directory it had no business creating.
        _harness.WriteConfiguration("every 1h");
        Directory.CreateDirectory(Path.Combine(_harness.StateDirectory, "vault"));

        var salt = RandomNumberGenerator.GetBytes(KekDerivation.SaltLength);
        var metadata = Path.Combine(_harness.StateDirectory, "sets", _harness.DocsSetId);
        Directory.CreateDirectory(metadata);
        using (var passphrase = Passphrase.Create(PassphraseText))
        using (var authority = WriteOnlyDerivation.Derive(
            passphrase, RepositoryCreationSettings.Default.KdfParameters, salt, KdfValidationMode.CreateRepository))
        {
            (await RepositoryLifecycle.CreateAsync(
                new LocalFileSystemObjectStore(metadata), authority.Credential, salt,
                RepositoryCreationSettings.Default.KdfParameters, createdBy: "drill",
                1_722_700_000_000UL, _timeout.Token)).Dispose();
        }

        await using var runtime = await StartWithoutPassphraseAsync(_harness.StateDirectory);
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<ServiceDescriptionResult>(
            await handler.ExecuteAsync(new DescribeServiceCommand(), _timeout.Token), out var description);

        Assert.IsInstanceOfType<ConfigurationChangeResult>(
            await handler.ExecuteAsync(
                new ProvisionWriteOnlySetCommand(
                    "docs", SealProvision(description.RestoreGrantRecipient!, PassphraseText, salt)),
                _timeout.Token),
            out var adopted);
        Assert.IsTrue(
            adopted.Lines.Any(line => line.Contains("adopted", StringComparison.Ordinal)),
            $"the existing metadata store must be adopted, not shadowed: {string.Join(" | ", adopted.Lines)}");
    }

    [TestMethod]
    public async Task WriteOnlySet_ProvisionBackupBrowseAndGrantedRestore_WorksWithoutAServicePassphrase()
    {
        _harness.WriteSourceFile("notes.txt", "sealed away and brought back");
        _harness.WriteSourceFile("photos/beach.jpg", new string('p', 4_000));
        _harness.WriteConfiguration("every 1h");
        Directory.CreateDirectory(Path.Combine(_harness.StateDirectory, "vault"));

        await using var runtime = await StartWithoutPassphraseAsync(_harness.StateDirectory);
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

        // The recipient key is published before any ceremony — it is what the
        // admin client seals to (ADR-0042 §4).
        Assert.IsInstanceOfType<ServiceDescriptionResult>(
            await handler.ExecuteAsync(new DescribeServiceCommand(), _timeout.Token), out var description);
        Assert.IsNotNull(description.RestoreGrantRecipient);

        // The client-side ceremony: derive from the passphrase, seal the
        // write bundle to the service. The passphrase never crosses.
        var salt = RandomNumberGenerator.GetBytes(KekDerivation.SaltLength);
        Assert.IsInstanceOfType<ConfigurationChangeResult>(
            await handler.ExecuteAsync(
                new ProvisionWriteOnlySetCommand(
                    "docs", SealProvision(description.RestoreGrantRecipient, PassphraseText, salt)),
                _timeout.Token),
            out var provisioned);
        Assert.IsTrue(
            provisioned.Lines.Any(line => line.Contains("write-only", StringComparison.Ordinal)),
            "the ceremony's result names what was created");

        // An envelope sealed to some OTHER recipient key is refused by name —
        // and never half-applies.
        var wrongRecipient = ContentSealing.PublicKeyOf(RandomNumberGenerator.GetBytes(32));
        Assert.IsInstanceOfType<ServiceError>(
            await handler.ExecuteAsync(
                new ProvisionWriteOnlySetCommand(
                    "docs",
                    SealProvision(Convert.ToHexStringLower(wrongRecipient), PassphraseText, salt)),
                _timeout.Token),
            out var wrongService);
        Assert.AreEqual(ServiceErrorReason.InvalidArgument, wrongService.Reason);
        Assert.Contains("different service", wrongService.Message, StringComparison.Ordinal);

        // No /keys/ object exists anywhere in the v2 archive (FR-WOR-001).
        Assert.IsFalse(
            Directory.Exists(Path.Combine(_harness.MetadataPath, "keys"))
            && Directory.EnumerateFileSystemEntries(Path.Combine(_harness.MetadataPath, "keys")).Any(),
            "a write-only repository stores no key object");

        // Backup, browse and plan — all on a service that holds no passphrase.
        await RunBackupAndWaitAsync(runtime, handler);

        // A records-level sweep is honest about the sealed plane (ADR-0042
        // §7): zero failures, the sealed count reported, and the check names
        // the incapacity as exactly that — never as damage.
        Assert.IsInstanceOfType<VerificationResult>(
            await handler.ExecuteAsync(new VerifyCommand("records"), _timeout.Token), out var verified);
        Assert.AreEqual(0L, verified.Failures, "sealed content must never verify as damage");
        Assert.IsTrue(verified.SealedRecords > 0, "the sealed records are reported, not silently passed");

        Assert.IsInstanceOfType<CheckResult>(
            await handler.ExecuteAsync(new CheckCommand("records"), _timeout.Token), out var checkedUp);
        var incapacity = Assert.ContainsSingle(checkedUp.Findings);
        Assert.Contains("restore grant", incapacity, StringComparison.Ordinal);
        Assert.Contains("Not damage", incapacity, StringComparison.Ordinal);

        // A person opens a backup with the passphrase or not at all
        // (FR-WOR-007): without a grant the open is refused by name.
        Assert.IsInstanceOfType<ServiceError>(
            await handler.ExecuteAsync(new OpenRestoreSourceCommand("docs"), _timeout.Token), out var ungranted);
        Assert.AreEqual(ServiceErrorReason.Refused, ungranted.Reason);

        // The service's own work — a drill — reads the structure plane on the
        // write bundle alone (FR-WOR-003): it opens, browses and plans.
        var own = new ServiceCommandHandler(runtime, RemoteBindingState.Off, CallerScope.Service);
        Assert.IsInstanceOfType<RestoreSourceOpenedResult>(
            await own.ExecuteAsync(new OpenRestoreSourceCommand("docs"), _timeout.Token), out var structure);
        var snapshotId = Assert.ContainsSingle(structure.Snapshots).SnapshotId;

        Assert.IsInstanceOfType<DirectoryResult>(
            await own.ExecuteAsync(
                new ListDirectoryCommand(snapshotId, null, Source: structure.SourceId), _timeout.Token),
            out var top);
        CollectionAssert.AreEquivalent(
            new[] { "notes.txt", "photos" }, top.Entries.Select(entry => entry.Name).ToArray());

        Assert.IsInstanceOfType<RestorePlanResult>(
            await own.ExecuteAsync(
                new PlanRestoreCommand(snapshotId, null, Source: structure.SourceId), _timeout.Token),
            out var plan);
        Assert.AreEqual(2, plan.Files);

        // A grant-less run is honest degradation, not a crash: every content
        // read reports sealed, the receipt says so, and nothing is written.
        var sealedOut = Path.Combine(_harness.WorkPath, "sealed");
        Assert.IsInstanceOfType<RestoreResult>(
            await own.ExecuteAsync(
                new RunRestoreCommand(
                    snapshotId, null, sealedOut, Source: structure.SourceId, InPlace: true),
                _timeout.Token),
            out var refusedRun);
        Assert.AreEqual(0, refusedRun.Restored);
        Assert.IsTrue(refusedRun.Failed > 0, "sealed content must not read without a grant");
        Assert.IsTrue(
            refusedRun.FailedSample!.Any(line => line.Contains("ContentSealed", StringComparison.Ordinal)),
            $"the failure names the sealed content: {string.Join("; ", refusedRun.FailedSample!)}");

        Assert.IsInstanceOfType<AcknowledgedResult>(
            await own.ExecuteAsync(new CloseRestoreSourceCommand(structure.SourceId), _timeout.Token));

        // The restore ceremony: re-enter the passphrase (client side), derive
        // against the descriptor's recorded salt and parameters, seal the
        // grant. The source opened with it restores byte-identically.
        Assert.IsInstanceOfType<RestoreSourceOpenedResult>(
            await handler.ExecuteAsync(
                new OpenRestoreSourceCommand(
                    "docs",
                    Envelope: await SealGrantAsync(description.RestoreGrantRecipient!, PassphraseText)),
                _timeout.Token),
            out var granted);

        var restoredOut = Path.Combine(_harness.WorkPath, "granted");
        Assert.IsInstanceOfType<RestoreResult>(
            await handler.ExecuteAsync(
                new RunRestoreCommand(
                    snapshotId, null, restoredOut, Source: granted.SourceId, InPlace: true),
                _timeout.Token),
            out var restored);
        Assert.AreEqual("complete", restored.Outcome);
        Assert.AreEqual(
            "sealed away and brought back", File.ReadAllText(Path.Combine(restoredOut, "notes.txt")));
        Assert.AreEqual(
            new string('p', 4_000), File.ReadAllText(Path.Combine(restoredOut, "photos", "beach.jpg")));

        // Closing the source is what ends the grant (ADR-0042 §5): the next
        // verb against the handle is an expiry, not a lingering capability.
        Assert.IsInstanceOfType<AcknowledgedResult>(
            await handler.ExecuteAsync(new CloseRestoreSourceCommand(granted.SourceId), _timeout.Token));
        Assert.IsInstanceOfType<ServiceError>(
            await handler.ExecuteAsync(
                new PlanRestoreCommand(snapshotId, null, Source: granted.SourceId), _timeout.Token),
            out var expired);
        Assert.Contains("expired", expired.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task WriteOnlySet_MovedToAFreshStateDirectory_NeedsAdoptionAndRefusesTheWrongPassphrase()
    {
        _harness.WriteSourceFile("notes.txt", "survives the migration");
        _harness.WriteConfiguration("every 1h");
        Directory.CreateDirectory(Path.Combine(_harness.StateDirectory, "vault"));

        string snapshotId;
        string recipient;

        // Machine A: provision, back up, and let the fan-out land the
        // replica in the vault — machine B's readable copy.
        await using (var runtime = await StartWithoutPassphraseAsync(_harness.StateDirectory))
        {
            var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
            Assert.IsInstanceOfType<ServiceDescriptionResult>(
                await handler.ExecuteAsync(new DescribeServiceCommand(), _timeout.Token), out var description);

            var salt = RandomNumberGenerator.GetBytes(KekDerivation.SaltLength);
            Assert.IsInstanceOfType<ConfigurationChangeResult>(
                await handler.ExecuteAsync(
                    new ProvisionWriteOnlySetCommand(
                        "docs", SealProvision(description.RestoreGrantRecipient!, PassphraseText, salt)),
                    _timeout.Token));

            await RunBackupAndWaitAsync(runtime, handler);

            Assert.IsInstanceOfType<SyncResult>(
                await handler.ExecuteAsync(new SyncCommand("docs", null), _timeout.Token));
            while (runtime.DestinationSync.Find(_harness.DocsSetId, "vault")
                is not { State: FallbackPlan.Application.DestinationSyncState.InSync })
            {
                _timeout.Token.ThrowIfCancellationRequested();
                await Task.Delay(50, _timeout.Token);
            }

            Assert.IsInstanceOfType<SnapshotsResult>(
                await handler.ExecuteAsync(new ListSnapshotsCommand(), _timeout.Token), out var listed);
            snapshotId = Assert.ContainsSingle(listed.Snapshots).SnapshotId;
        }

        // Machine B: the set's metadata store moved, the rest of the state
        // directory — write credential included — did not. Even metadata is
        // unreadable until an adoption, and the refusal says so (ADR-0042
        // §10, decision the plan-rejection feedback made binding).
        var stateB = Path.Combine(_harness.WorkPath, "state-b");
        var metadataB = Path.Combine(stateB, "sets", _harness.DocsSetId);
        CopyTree(_harness.MetadataPath, metadataB);
        File.Copy(
            Path.Combine(_harness.StateDirectory, "config.json"),
            Path.Combine(stateB, "config.json"));

        await using (var runtime = await StartWithoutPassphraseAsync(stateB))
        {
            var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);

            var refused = await Assert.ThrowsExactlyAsync<RepositoryOpenException>(async () =>
                await handler.ExecuteAsync(new OpenRestoreSourceCommand("docs"), _timeout.Token));
            Assert.Contains("provision", refused.Message, StringComparison.OrdinalIgnoreCase);

            Assert.IsInstanceOfType<ServiceDescriptionResult>(
                await handler.ExecuteAsync(new DescribeServiceCommand(), _timeout.Token), out var description);
            recipient = description.RestoreGrantRecipient!;

            // The new service instance has its own recipient key — a moved
            // state directory must not mean a portable grant target.
            var descriptor = await RepositoryLifecycle.ReadDescriptorAsync(
                new LocalFileSystemObjectStore(metadataB), _timeout.Token);

            // The wrong passphrase derives a bundle whose public key does not
            // match the descriptor — refused before anything is stored.
            Assert.IsInstanceOfType<ServiceError>(
                await handler.ExecuteAsync(
                    new ProvisionWriteOnlySetCommand(
                        "docs",
                        SealProvision(
                            recipient, "not the passphrase this archive was born from",
                            descriptor.KdfSalt.ToArray(), descriptor.KdfParameters)),
                    _timeout.Token),
                out var wrongPassphrase);
            Assert.AreEqual(ServiceErrorReason.InvalidArgument, wrongPassphrase.Reason);
            Assert.Contains("does not match", wrongPassphrase.Message, StringComparison.Ordinal);

            // Adoption with the right passphrase, against the descriptor's
            // recorded salt and parameters — then metadata reads again.
            Assert.IsInstanceOfType<ConfigurationChangeResult>(
                await handler.ExecuteAsync(
                    new ProvisionWriteOnlySetCommand(
                        "docs",
                        SealProvision(
                            recipient, PassphraseText,
                            descriptor.KdfSalt.ToArray(), descriptor.KdfParameters)),
                    _timeout.Token),
                out var adopted);
            Assert.IsTrue(
                adopted.Lines.Any(line => line.Contains("adopted", StringComparison.Ordinal)),
                "adoption is named as adoption, not creation");

            // The metadata store opens again — metadata is readable, which
            // is exactly what adoption bought. (The per-archive catalogue is
            // machine-local derived state, so machine B browses through the
            // replica source, which rebuilds its own from the repository.)
            var own = new ServiceCommandHandler(runtime, RemoteBindingState.Off, CallerScope.Service);
            Assert.IsInstanceOfType<RestoreSourceOpenedResult>(
                await own.ExecuteAsync(new OpenRestoreSourceCommand("docs"), _timeout.Token), out var reopened);
            Assert.IsInstanceOfType<AcknowledgedResult>(
                await own.ExecuteAsync(new CloseRestoreSourceCommand(reopened.SourceId), _timeout.Token));

            Assert.IsInstanceOfType<RestoreSourceOpenedResult>(
                await own.ExecuteAsync(new OpenRestoreSourceCommand("docs", "vault"), _timeout.Token),
                out var browsable);
            Assert.AreEqual(snapshotId, Assert.ContainsSingle(browsable.Snapshots).SnapshotId);
            Assert.IsInstanceOfType<AcknowledgedResult>(
                await own.ExecuteAsync(new CloseRestoreSourceCommand(browsable.SourceId), _timeout.Token));

            // And the granted restore works on machine B — passphrase, not
            // state, is what carries restore capability across machines.
            Assert.IsInstanceOfType<RestoreSourceOpenedResult>(
                await handler.ExecuteAsync(
                    new OpenRestoreSourceCommand(
                        "docs", "vault", Envelope: await SealGrantAsync(recipient, PassphraseText)),
                    _timeout.Token),
                out var granted);
            var restoredOut = Path.Combine(_harness.WorkPath, "machine-b");
            Assert.IsInstanceOfType<RestoreResult>(
                await handler.ExecuteAsync(
                    new RunRestoreCommand(
                        snapshotId, null, restoredOut, Source: granted.SourceId, InPlace: true),
                    _timeout.Token),
                out var restored);
            Assert.AreEqual("complete", restored.Outcome);
            Assert.AreEqual(
                "survives the migration", File.ReadAllText(Path.Combine(restoredOut, "notes.txt")));
        }
    }

    [TestMethod]
    public async Task ProvisionWriteOnlySet_MalformedOrCrossPurposeEnvelopes_AreRefusedAndReProvisionIsAdoption()
    {
        _harness.WriteSourceFile("notes.txt", "the envelope gauntlet");
        _harness.WriteConfiguration("every 1h");
        Directory.CreateDirectory(Path.Combine(_harness.StateDirectory, "vault"));

        await using var runtime = await StartWithoutPassphraseAsync(_harness.StateDirectory);
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<ServiceDescriptionResult>(
            await handler.ExecuteAsync(new DescribeServiceCommand(), _timeout.Token), out var description);

        // Not hex at all: refused by name before anything is opened.
        Assert.IsInstanceOfType<ServiceError>(
            await handler.ExecuteAsync(
                new ProvisionWriteOnlySetCommand("docs", "zz this is not hex zz"), _timeout.Token),
            out var notHex);
        Assert.AreEqual(ServiceErrorReason.InvalidArgument, notHex.Reason);
        Assert.Contains("not hex", notHex.Message, StringComparison.Ordinal);

        // Provision properly, so a real grant envelope exists to replay.
        var salt = RandomNumberGenerator.GetBytes(KekDerivation.SaltLength);
        Assert.IsInstanceOfType<ConfigurationChangeResult>(
            await handler.ExecuteAsync(
                new ProvisionWriteOnlySetCommand(
                    "docs", SealProvision(description.RestoreGrantRecipient!, PassphraseText, salt)),
                _timeout.Token));

        // A RESTORE-GRANT envelope replayed as a provision: sealed to the
        // right recipient but under the grant purpose, so the AAD separation
        // refuses it exactly like a foreign envelope — purposes never blur.
        Assert.IsInstanceOfType<ServiceError>(
            await handler.ExecuteAsync(
                new ProvisionWriteOnlySetCommand(
                    "docs", await SealGrantAsync(description.RestoreGrantRecipient!, PassphraseText)),
                _timeout.Token),
            out var crossPurpose);
        Assert.AreEqual(ServiceErrorReason.InvalidArgument, crossPurpose.Reason);
        Assert.Contains("different service", crossPurpose.Message, StringComparison.Ordinal);

        // Re-provisioning the provisioned set with the same passphrase is an
        // idempotent adoption, never a destructive re-creation.
        var descriptor = await RepositoryLifecycle.ReadDescriptorAsync(
            new LocalFileSystemObjectStore(_harness.MetadataPath), _timeout.Token);
        Assert.IsInstanceOfType<ConfigurationChangeResult>(
            await handler.ExecuteAsync(
                new ProvisionWriteOnlySetCommand(
                    "docs",
                    SealProvision(
                        description.RestoreGrantRecipient!, PassphraseText,
                        descriptor.KdfSalt.ToArray(), descriptor.KdfParameters)),
                _timeout.Token),
            out var readopted);
        Assert.IsTrue(
            readopted.Lines.Any(line => line.Contains("adopted", StringComparison.Ordinal)),
            "a re-provision of the same archive is named an adoption");
    }

    [TestMethod]
    public async Task OpenRestoreSource_MalformedWrongServiceOrWrongPassphraseGrants_AreRefusedByName()
    {
        _harness.WriteSourceFile("notes.txt", "granted or refused, never confused");
        _harness.WriteConfiguration("every 1h");
        Directory.CreateDirectory(Path.Combine(_harness.StateDirectory, "vault"));

        await using var runtime = await StartWithoutPassphraseAsync(_harness.StateDirectory);
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<ServiceDescriptionResult>(
            await handler.ExecuteAsync(new DescribeServiceCommand(), _timeout.Token), out var description);

        var salt = RandomNumberGenerator.GetBytes(KekDerivation.SaltLength);
        var provisionEnvelope = SealProvision(description.RestoreGrantRecipient!, PassphraseText, salt);
        Assert.IsInstanceOfType<ConfigurationChangeResult>(
            await handler.ExecuteAsync(
                new ProvisionWriteOnlySetCommand("docs", provisionEnvelope), _timeout.Token));
        await RunBackupAndWaitAsync(runtime, handler);

        // Not hex.
        Assert.IsInstanceOfType<ServiceError>(
            await handler.ExecuteAsync(
                new OpenRestoreSourceCommand("docs", Envelope: "certainly not hex"), _timeout.Token),
            out var notHex);
        Assert.AreEqual(ServiceErrorReason.InvalidArgument, notHex.Reason);
        Assert.Contains("not hex", notHex.Message, StringComparison.Ordinal);

        // The PROVISION envelope replayed as a grant: right recipient, wrong
        // purpose — the AAD separation holds in this direction too.
        Assert.IsInstanceOfType<ServiceError>(
            await handler.ExecuteAsync(
                new OpenRestoreSourceCommand("docs", Envelope: provisionEnvelope), _timeout.Token),
            out var crossPurpose);
        Assert.AreEqual(ServiceErrorReason.InvalidArgument, crossPurpose.Reason);
        Assert.Contains("different service", crossPurpose.Message, StringComparison.Ordinal);

        // A grant derived from the WRONG passphrase: it opens (it was sealed
        // to this service), but the scalar does not reproduce the
        // repository's sealing key — a wrong passphrase at the client,
        // refused by name, never a damage claim.
        Assert.IsInstanceOfType<ServiceError>(
            await handler.ExecuteAsync(
                new OpenRestoreSourceCommand(
                    "docs",
                    Envelope: await SealGrantFromWrongPassphraseAsync(description.RestoreGrantRecipient!)),
                _timeout.Token),
            out var wrongPassphrase);
        Assert.AreEqual(ServiceErrorReason.InvalidArgument, wrongPassphrase.Reason);
        Assert.Contains("not this repository's", wrongPassphrase.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task OpenRestoreSource_ACorruptStoredWriteCredential_RefusesByNamingAdoption()
    {
        _harness.WriteSourceFile("notes.txt", "the credential rots");
        _harness.WriteConfiguration("every 1h");
        Directory.CreateDirectory(Path.Combine(_harness.StateDirectory, "vault"));

        await using (var runtime = await StartWithoutPassphraseAsync(_harness.StateDirectory))
        {
            var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
            Assert.IsInstanceOfType<ServiceDescriptionResult>(
                await handler.ExecuteAsync(new DescribeServiceCommand(), _timeout.Token), out var description);

            var salt = RandomNumberGenerator.GetBytes(KekDerivation.SaltLength);
            Assert.IsInstanceOfType<ConfigurationChangeResult>(
                await handler.ExecuteAsync(
                    new ProvisionWriteOnlySetCommand(
                        "docs", SealProvision(description.RestoreGrantRecipient!, PassphraseText, salt)),
                    _timeout.Token));
            await RunBackupAndWaitAsync(runtime, handler);
        }

        // Rot the stored credential in place: still a file, no longer a
        // credential. The next service life must name it as damage — the
        // remedy is adoption — never a silent "not provisioned".
        var credentialPath = Path.Combine(
            _harness.StateDirectory, "write-credentials", $"{_harness.DocsSetId}.bin");
        var bytes = await File.ReadAllBytesAsync(credentialPath, _timeout.Token);
        bytes[0] ^= 0x01;
        await File.WriteAllBytesAsync(credentialPath, bytes, _timeout.Token);

        await using (var runtime = await StartWithoutPassphraseAsync(_harness.StateDirectory))
        {
            var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
            var refused = await Assert.ThrowsExactlyAsync<RepositoryOpenException>(async () =>
                await handler.ExecuteAsync(new OpenRestoreSourceCommand("docs"), _timeout.Token));
            Assert.Contains("adopt", refused.Message, StringComparison.Ordinal);
            Assert.Contains(_harness.DocsSetId, refused.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// The client half of the provisioning ceremony: Argon2id where the
    /// person typed, the write bundle sealed to the service's published
    /// recipient key, rendered as the contract's hex string.
    /// </summary>
    private static string SealProvision(
        string recipientHex, string passphraseText, byte[] salt, Argon2Parameters? parameters = null)
    {
        var kdfParameters = parameters ?? RepositoryCreationSettings.Default.KdfParameters;
        using var passphrase = Passphrase.Create(passphraseText);
        using var authority = WriteOnlyDerivation.Derive(
            passphrase, kdfParameters, salt, KdfValidationMode.OpenRepository);
        return Convert.ToHexStringLower(
            WriteOnlyProvisioning.SealProvision(
                Convert.FromHexString(recipientHex), authority, salt, kdfParameters));
    }

    /// <summary>
    /// The client half of the restore ceremony: re-derive against the
    /// descriptor's recorded salt and parameters, prove by public-key
    /// equality, seal the scalar alone.
    /// </summary>
    private async Task<string> SealGrantAsync(string recipientHex, string passphraseText)
    {
        var descriptor = await RepositoryLifecycle.ReadDescriptorAsync(
            new LocalFileSystemObjectStore(_harness.MetadataPath), _timeout.Token);
        using var passphrase = Passphrase.Create(passphraseText);
        Assert.IsTrue(
            RepositoryLifecycle.TryDeriveReadAuthority(descriptor, passphrase, out var authority),
            "the drill's passphrase reproduces the repository's keys");
        using (authority)
        {
            return Convert.ToHexStringLower(
                WriteOnlyProvisioning.SealGrant(
                    Convert.FromHexString(recipientHex), authority!.SealingPrivateKey));
        }
    }

    /// <summary>
    /// A grant sealed correctly to this service — but derived from a
    /// passphrase that is not this repository's, against the descriptor's
    /// own salt and parameters so only the passphrase is wrong.
    /// </summary>
    private async Task<string> SealGrantFromWrongPassphraseAsync(string recipientHex)
    {
        var descriptor = await RepositoryLifecycle.ReadDescriptorAsync(
            new LocalFileSystemObjectStore(_harness.MetadataPath), _timeout.Token);
        using var passphrase = Passphrase.Create("emphatically not the passphrase of this drill");
        using var authority = WriteOnlyDerivation.Derive(
            passphrase, descriptor.KdfParameters, descriptor.KdfSalt.ToArray(), KdfValidationMode.OpenRepository);
        return Convert.ToHexStringLower(
            WriteOnlyProvisioning.SealGrant(
                Convert.FromHexString(recipientHex), authority.SealingPrivateKey));
    }

    [TestMethod]
    public async Task Retention_AWriteOnlySetApplyingWithoutAReclaimGrant_IsRefusedByName()
    {
        // The decision's whole point, end to end (ADR-0055 §2, §6). This
        // service holds the key that publishes and not the key that
        // authorises a deletion, so applying retention without a grant must
        // be a stated refusal — never a quiet fall back to the publication
        // key, which is the capability being taken away.
        _harness.WriteConfiguration("every 1h");
        Directory.CreateDirectory(Path.Combine(_harness.StateDirectory, "vault"));

        await using var runtime = await StartWithoutPassphraseAsync(_harness.StateDirectory);
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<ServiceDescriptionResult>(
            await handler.ExecuteAsync(new DescribeServiceCommand(), _timeout.Token), out var description);

        var salt = RandomNumberGenerator.GetBytes(KekDerivation.SaltLength);
        Assert.IsInstanceOfType<ConfigurationChangeResult>(
            await handler.ExecuteAsync(
                new ProvisionWriteOnlySetCommand(
                    "docs", SealProvision(description.RestoreGrantRecipient!, PassphraseText, salt)),
                _timeout.Token));

        // A dry run authors nothing, so it needs no authority — refusing to
        // even report would make the safe half of retention depend on the
        // dangerous half's credential.
        Assert.IsInstanceOfType<RetentionResult>(
            await handler.ExecuteAsync(new RetentionCommand(Apply: false), _timeout.Token));

        var applied = await handler.ExecuteAsync(new RetentionCommand(Apply: true), _timeout.Token);
        Assert.IsInstanceOfType<ServiceError>(applied, out var refusal);
        Assert.AreEqual(ServiceErrorReason.Refused, refusal.Reason);
        Assert.AreEqual(
            "Set 'docs': applying retention needs a reclaim grant: this service holds the key that publishes and not "
            + "the key that authorises a deletion (ADR-0055). Derive the grant from the passphrase, seal it to this "
            + "service's recipient key, and send it with the command.",
            refusal.Message);
    }

    [TestMethod]
    public async Task Retention_AWriteOnlySetWithItsReclaimGrant_Applies()
    {
        _harness.WriteConfiguration("every 1h");
        Directory.CreateDirectory(Path.Combine(_harness.StateDirectory, "vault"));

        await using var runtime = await StartWithoutPassphraseAsync(_harness.StateDirectory);
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<ServiceDescriptionResult>(
            await handler.ExecuteAsync(new DescribeServiceCommand(), _timeout.Token), out var description);

        var salt = RandomNumberGenerator.GetBytes(KekDerivation.SaltLength);
        Assert.IsInstanceOfType<ConfigurationChangeResult>(
            await handler.ExecuteAsync(
                new ProvisionWriteOnlySetCommand(
                    "docs", SealProvision(description.RestoreGrantRecipient!, PassphraseText, salt)),
                _timeout.Token));

        var granted = await handler.ExecuteAsync(
            new RetentionCommand(
                Apply: true,
                ReclaimGrant: SealReclaimGrant(description.RestoreGrantRecipient!, PassphraseText, salt)),
            _timeout.Token);

        Assert.IsInstanceOfType<RetentionResult>(
            granted,
            granted is ServiceError error ? error.Message : granted.GetType().Name);
    }

    [TestMethod]
    public async Task Retention_AReclaimGrantFromAnotherPassphrase_IsRefusedBeforeItAuthorsAnything()
    {
        _harness.WriteConfiguration("every 1h");
        Directory.CreateDirectory(Path.Combine(_harness.StateDirectory, "vault"));

        await using var runtime = await StartWithoutPassphraseAsync(_harness.StateDirectory);
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<ServiceDescriptionResult>(
            await handler.ExecuteAsync(new DescribeServiceCommand(), _timeout.Token), out var description);

        var salt = RandomNumberGenerator.GetBytes(KekDerivation.SaltLength);
        Assert.IsInstanceOfType<ConfigurationChangeResult>(
            await handler.ExecuteAsync(
                new ProvisionWriteOnlySetCommand(
                    "docs", SealProvision(description.RestoreGrantRecipient!, PassphraseText, salt)),
                _timeout.Token));

        // Sealed correctly to this service, and derived from the wrong
        // passphrase. It opens; it is not this repository's authority.
        var wrong = await handler.ExecuteAsync(
            new RetentionCommand(
                Apply: true,
                ReclaimGrant: SealReclaimGrant(
                    description.RestoreGrantRecipient!, "emphatically not this set's passphrase", salt)),
            _timeout.Token);

        // No tombstone is on disk yet, and the archive's own credential
        // carries the reclaim public key (ADR-0055 §5), so the grant is
        // measured against that. A wrong grant would otherwise write the
        // first tombstone, and every later true grant would be refused for
        // disagreeing with it.
        Assert.IsInstanceOfType<ServiceError>(wrong, out var refusal);
        Assert.AreEqual(ServiceErrorReason.InvalidArgument, refusal.Reason);
        Assert.Contains("'docs'", refusal.Message, StringComparison.Ordinal);
        Assert.IsFalse(
            Directory.EnumerateFiles(_harness.StateDirectory, "*", SearchOption.AllDirectories)
                .Any(path => path.Contains("tombstones", StringComparison.Ordinal)),
            "a refused grant authors nothing");
    }

    [TestMethod]
    public async Task Retention_TwoSetsUnderSaltsOfTheirOwn_ApplyWithAGrantEach()
    {
        // A set adopted from a destination keeps the salt it was born under
        // (ADR-0061), so one grant cannot authorise every set. The map carries
        // one per set, keyed by its id.
        _harness.WriteConfiguration("every 1h", withSecondSet: true);
        Directory.CreateDirectory(Path.Combine(_harness.StateDirectory, "vault"));
        await using var runtime = await StartWithoutPassphraseAsync(_harness.StateDirectory);
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var (recipient, docsSalt, extraSalt) = await ProvisionBothSetsAsync(handler);

        var applied = await handler.ExecuteAsync(
            new RetentionCommand(
                Apply: true,
                ReclaimGrants: new Dictionary<string, string>
                {
                    [_harness.DocsSetId] = SealReclaimGrant(recipient, PassphraseText, docsSalt),
                    [ExtraSetId] = SealReclaimGrant(recipient, PassphraseText, extraSalt),
                }),
            _timeout.Token);

        Assert.IsInstanceOfType<RetentionResult>(
            applied, applied is ServiceError error ? error.Message : applied.GetType().Name);
        var result = (RetentionResult)applied;
        Assert.IsFalse(
            result.Lines.Any(line => line.Contains("no reclaim grant", StringComparison.Ordinal)),
            string.Join(Environment.NewLine, result.Lines));
    }

    [TestMethod]
    public async Task Retention_ASetTheGrantsDoNotName_IsReportedAndLeftAlone_WhileTheOthersApply()
    {
        // A passphrase that opens some sets and not others (an archive adopted
        // under another one) still lets those it opens be collected; the rest
        // are said, not silently skipped and not a reason to refuse the run.
        _harness.WriteConfiguration("every 1h", withSecondSet: true);
        Directory.CreateDirectory(Path.Combine(_harness.StateDirectory, "vault"));
        await using var runtime = await StartWithoutPassphraseAsync(_harness.StateDirectory);
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var (recipient, docsSalt, _) = await ProvisionBothSetsAsync(handler);

        var applied = await handler.ExecuteAsync(
            new RetentionCommand(
                Apply: true,
                ReclaimGrants: new Dictionary<string, string>
                {
                    [_harness.DocsSetId] = SealReclaimGrant(recipient, PassphraseText, docsSalt),
                }),
            _timeout.Token);

        Assert.IsInstanceOfType<RetentionResult>(
            applied, applied is ServiceError error ? error.Message : applied.GetType().Name);
        var result = (RetentionResult)applied;
        var extra = Assert.ContainsSingle(result.Lines.Where(line =>
            line.StartsWith("extra:", StringComparison.Ordinal)
            && line.Contains("no reclaim grant", StringComparison.Ordinal)));
        Assert.Contains("not applied", extra, StringComparison.Ordinal);
        Assert.IsFalse(
            result.Lines.Any(line =>
                line.StartsWith("docs:", StringComparison.Ordinal)
                && line.Contains("no reclaim grant", StringComparison.Ordinal)),
            "the set the grants name is collected");
    }

    [TestMethod]
    public async Task Retention_AGrantSentUnderAnotherSetsId_IsRefusedBeforeItAuthorsAnything()
    {
        _harness.WriteConfiguration("every 1h", withSecondSet: true);
        Directory.CreateDirectory(Path.Combine(_harness.StateDirectory, "vault"));
        await using var runtime = await StartWithoutPassphraseAsync(_harness.StateDirectory);
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        var (recipient, docsSalt, extraSalt) = await ProvisionBothSetsAsync(handler);

        // The right passphrase, each grant under the other set's salt.
        var crossed = await handler.ExecuteAsync(
            new RetentionCommand(
                Apply: true,
                ReclaimGrants: new Dictionary<string, string>
                {
                    [_harness.DocsSetId] = SealReclaimGrant(recipient, PassphraseText, extraSalt),
                    [ExtraSetId] = SealReclaimGrant(recipient, PassphraseText, docsSalt),
                }),
            _timeout.Token);

        Assert.IsInstanceOfType<ServiceError>(crossed, out var refusal);
        Assert.AreEqual(ServiceErrorReason.InvalidArgument, refusal.Reason);
        Assert.IsFalse(
            Directory.EnumerateFiles(_harness.StateDirectory, "*", SearchOption.AllDirectories)
                .Any(path => path.Contains("tombstones", StringComparison.Ordinal)),
            "a refused grant authors nothing");
    }

    [TestMethod]
    public async Task Retention_ARestoreGrantSentAsTheReclaimGrant_IsRefusedBeforeItAuthorsAnything()
    {
        // The two grants are sealed to the same recipient key in the same
        // shape, so a restore grant opens where a reclaim grant should. What
        // it carries is the sealing scalar, and the credential's reclaim
        // public key tells the two apart before any tombstone exists.
        _harness.WriteConfiguration("every 1h");
        Directory.CreateDirectory(Path.Combine(_harness.StateDirectory, "vault"));

        await using var runtime = await StartWithoutPassphraseAsync(_harness.StateDirectory);
        var handler = new ServiceCommandHandler(runtime, RemoteBindingState.Off);
        Assert.IsInstanceOfType<ServiceDescriptionResult>(
            await handler.ExecuteAsync(new DescribeServiceCommand(), _timeout.Token), out var description);

        var salt = RandomNumberGenerator.GetBytes(KekDerivation.SaltLength);
        Assert.IsInstanceOfType<ConfigurationChangeResult>(
            await handler.ExecuteAsync(
                new ProvisionWriteOnlySetCommand(
                    "docs", SealProvision(description.RestoreGrantRecipient!, PassphraseText, salt)),
                _timeout.Token));

        var sent = await handler.ExecuteAsync(
            new RetentionCommand(
                Apply: true,
                ReclaimGrants: new Dictionary<string, string>
                {
                    [_harness.DocsSetId] = await SealGrantAsync(description.RestoreGrantRecipient!, PassphraseText),
                }),
            _timeout.Token);

        Assert.IsInstanceOfType<ServiceError>(sent, out var refusal);
        Assert.AreEqual(ServiceErrorReason.InvalidArgument, refusal.Reason);
        Assert.Contains("'docs'", refusal.Message, StringComparison.Ordinal);
        Assert.IsFalse(
            Directory.EnumerateFiles(_harness.StateDirectory, "*", SearchOption.AllDirectories)
                .Any(path => path.Contains("tombstones", StringComparison.Ordinal)),
            "a refused grant authors nothing");
    }

    [TestMethod]
    public async Task RetentionVerb_TwoSetsUnderSaltsOfTheirOwn_DeriveAGrantEach()
    {
        // The agent's own verb on an installation provisioned set by set:
        // there is no installation credential to derive under, and each
        // archive was born under a salt of its own, so the verb derives a
        // grant per set from what each archive's descriptor records.
        _harness.WriteConfiguration("every 1h", withSecondSet: true);
        Directory.CreateDirectory(Path.Combine(_harness.StateDirectory, "vault"));
        await using (var runtime = await StartWithoutPassphraseAsync(_harness.StateDirectory))
        {
            await ProvisionBothSetsAsync(new ServiceCommandHandler(runtime, RemoteBindingState.Off));
        }

        var variable = "FBP_WRITE_ONLY_VERB_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(variable, PassphraseText);
        try
        {
            var result = await HostHarness.RunAsync(
                AgentHost.RunAsync,
                "retention", "--archives", _harness.ArchivesRoot, "--state", _harness.StateDirectory,
                "--passphrase-env", variable, "--apply");

            Assert.AreEqual(0, result.ExitCode, result.All);
            Assert.DoesNotContain("no reclaim grant", result.All, StringComparison.Ordinal);
            Assert.Contains("extra: ", result.Output, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }

    /// <summary>The harness's second set, which <c>WriteConfiguration(…, withSecondSet: true)</c> declares.</summary>
    private static readonly string ExtraSetId = new('b', 32);

    /// <summary>
    /// Provisions the harness's two sets write-only, each under a salt of its
    /// own, and answers the service's recipient key and the two salts.
    /// </summary>
    private async Task<(string Recipient, byte[] DocsSalt, byte[] ExtraSalt)> ProvisionBothSetsAsync(
        ServiceCommandHandler handler)
    {
        Assert.IsInstanceOfType<ServiceDescriptionResult>(
            await handler.ExecuteAsync(new DescribeServiceCommand(), _timeout.Token), out var description);
        var recipient = description.RestoreGrantRecipient!;

        var docsSalt = RandomNumberGenerator.GetBytes(KekDerivation.SaltLength);
        var extraSalt = RandomNumberGenerator.GetBytes(KekDerivation.SaltLength);
        foreach (var (name, salt) in new[] { ("docs", docsSalt), ("extra", extraSalt) })
        {
            Assert.IsInstanceOfType<ConfigurationChangeResult>(
                await handler.ExecuteAsync(
                    new ProvisionWriteOnlySetCommand(name, SealProvision(recipient, PassphraseText, salt)),
                    _timeout.Token));
        }

        return (recipient, docsSalt, extraSalt);
    }

    private static string SealReclaimGrant(string recipientHex, string passphraseText, byte[] salt)
    {
        using var passphrase = Passphrase.Create(passphraseText);
        using var authority = WriteOnlyDerivation.Derive(
            passphrase, RepositoryCreationSettings.Default.KdfParameters, salt, KdfValidationMode.OpenRepository);
        return Convert.ToHexStringLower(
            WriteOnlyProvisioning.SealReclaimGrant(
                Convert.FromHexString(recipientHex), authority.ReclaimKeySeed));
    }

    private async Task RunBackupAndWaitAsync(ServiceRuntime runtime, ServiceCommandHandler handler)
    {
        var progress = runtime.Progress.WatchAsync(_timeout.Token);
        var watching = Task.Run(
            async () =>
            {
                await foreach (var observation in progress)
                {
                    if (observation.Progress.State is JobState.Complete or JobState.CompletedWithFailures)
                    {
                        return observation.Progress.State;
                    }
                }

                return JobState.Pending;
            },
            _timeout.Token);

        Assert.IsInstanceOfType<JobAcceptedResult>(
            await handler.ExecuteAsync(new RunBackupCommand("docs", Full: false), _timeout.Token));
        Assert.AreEqual(JobState.Complete, await watching, "the write-only backup completes");
    }

    private static void CopyTree(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private async Task<ServiceRuntime> StartWithoutPassphraseAsync(string stateDirectory) =>
        await ServiceRuntime.StartAsync(
            new ServiceOptions
            {
                ArchivesRoot = _harness.ArchivesRoot,
                StateDirectory = stateDirectory,
            },
            _timeout.Token);
}
