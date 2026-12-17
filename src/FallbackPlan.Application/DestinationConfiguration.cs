using System.Text.Json;
using System.Text.Json.Serialization;
using FallbackPlan.Application.Resources;
using FallbackPlan.Domain;

namespace FallbackPlan.Application;

/// <summary>
/// The destination kinds a configuration may declare (ADR-0034 §5).
/// <see cref="LocalPath"/>, <see cref="Peer"/>, <see cref="S3"/> and
/// <see cref="AzureBlob"/> are operational; <see cref="Dropbox"/> is accepted
/// by validation and refused at runtime as a stated incapacity until its
/// provider exists (FR-DEST-005, ADR-0091, ADR-0093).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<DestinationKind>))]
public enum DestinationKind
{
    /// <summary>A directory on a local or removable drive.</summary>
    [JsonStringEnumMemberName("local-path")]
    LocalPath,

    /// <summary>A paired FallbackPlan instance, reached over the peer protocol.</summary>
    [JsonStringEnumMemberName("peer")]
    Peer,

    /// <summary>A bucket of an S3-compatible object store, spoken to over the S3 API (ADR-0091).</summary>
    [JsonStringEnumMemberName("s3")]
    S3,

    /// <summary>A container of an Azure Blob storage account, spoken to over the Blob API (ADR-0093).</summary>
    [JsonStringEnumMemberName("azure-blob")]
    AzureBlob,

    /// <summary>Dropbox — reserved, not yet served.</summary>
    [JsonStringEnumMemberName("dropbox")]
    Dropbox,
}

/// <summary>What a destination's kind says about it, asked once rather than at each place that cares.</summary>
public static class DestinationKinds
{
    /// <summary>
    /// Whether the kind is an object store on the far side of a network — a
    /// bucket or a container, spoken to over its API with a credential only
    /// the service holds (ADR-0091, ADR-0093). Such a store is synced, read
    /// back, restored from, drilled and swept as a local path is, except that
    /// every read is a request its provider may charge for, so it is drilled
    /// and swept only on a cadence its operator states, and a backup never
    /// writes through it.
    /// </summary>
    /// <param name="kind">The kind.</param>
    public static bool IsObjectStore(this DestinationKind kind) => kind is DestinationKind.S3 or DestinationKind.AzureBlob;
}

/// <summary>
/// Where a destination sits relative to the source (FR-SNP-007, ADR-0018):
/// the four answers to "if this machine is destroyed, does a copy survive?".
/// Ordered — a larger value survives strictly more.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<FailureDomain>))]
public enum FailureDomain
{
    /// <summary>On the source's own volume — survives mistakes, nothing physical.</summary>
    [JsonStringEnumMemberName("same-volume")]
    SameVolume = 0,

    /// <summary>A second disk in the source machine — survives disk failure, not theft, fire, or ransomware.</summary>
    [JsonStringEnumMemberName("same-machine")]
    SameMachine = 1,

    /// <summary>A NAS or peer on the same LAN — survives machine loss, not site loss.</summary>
    [JsonStringEnumMemberName("same-site")]
    SameSite = 2,

    /// <summary>An offsite peer or cloud store.</summary>
    [JsonStringEnumMemberName("independent")]
    Independent = 3,
}

/// <summary>How requests to an S3-compatible destination name its bucket (ADR-0091).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BucketAddressing>))]
public enum BucketAddressing
{
    /// <summary><c>https://endpoint/bucket/key</c> — what every S3-compatible store answers, and the default.</summary>
    [JsonStringEnumMemberName("path")]
    Path,

    /// <summary><c>https://bucket.endpoint/key</c> — for a store that has retired path addressing.</summary>
    [JsonStringEnumMemberName("virtual-host")]
    VirtualHost,
}

/// <summary>
/// Whether a destination must prove it holds what it claims (FR-VER-006,
/// peer-protocol 04 §1).
/// </summary>
/// <remarks>
/// There are exactly two values and no boolean, deliberately. Verification is
/// the stated mitigation for a destination that discards data and says
/// otherwise (<c>threat-model</c> T-8), and a mitigation the defended-against
/// party may decline in silence is not a mitigation. Keeping an unverifiable
/// destination therefore takes the word <see cref="AcknowledgedNone"/> in the
/// configuration file — a value nobody types by accident, carrying its own
/// acknowledgement the way FR-DED-004's does for unverified dedup.
/// </remarks>
[JsonConverter(typeof(JsonStringEnumConverter<VerificationPolicy>))]
public enum VerificationPolicy
{
    /// <summary>The destination must answer challenges; one that cannot is refused.</summary>
    [JsonStringEnumMemberName("required")]
    Required = 0,

    /// <summary>
    /// This destination is knowingly kept without proof. It still receives
    /// backups and still counts as a copy, but it can never report
    /// <c>verified</c>: its status reads <c>unprovable (accepted)</c>.
    /// </summary>
    [JsonStringEnumMemberName("acknowledged-none")]
    AcknowledgedNone = 1,
}

/// <summary>
/// One declared destination: a named place backup sets replicate to,
/// referenced from sets by name (FR-DEST-001). Addresses live here and only
/// here — a pairing grant holds a key and terms, never an endpoint
/// (FR-DEST-006) — which is why the exported configuration, while still
/// secret-free, now names who stores the backups and where.
/// </summary>
public sealed record DestinationConfiguration
{
    /// <summary>The destination's 16-byte identity, lowercase hex.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Human-readable name; what sets reference.</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>What this destination is.</summary>
    [JsonPropertyName("kind")]
    public required DestinationKind Kind { get; init; }

    /// <summary>The directory, for <see cref="DestinationKind.LocalPath"/>.</summary>
    [JsonPropertyName("path")]
    public string? Path { get; init; }

    /// <summary>The pinned peer fingerprint, for <see cref="DestinationKind.Peer"/>.</summary>
    [JsonPropertyName("fingerprint")]
    public string? Fingerprint { get; init; }

    /// <summary>
    /// The endpoint: the host and port to dial for <see cref="DestinationKind.Peer"/>,
    /// the store's base URL for <see cref="DestinationKind.S3"/>, or the
    /// account's blob endpoint for <see cref="DestinationKind.AzureBlob"/> —
    /// optional there, and absent means the account's host at the public
    /// service.
    /// </summary>
    [JsonPropertyName("endpoint")]
    public string? Endpoint { get; init; }

    /// <summary>The region an S3-compatible store's signatures are scoped to when none is declared.</summary>
    public const string DefaultS3Region = "us-east-1";

    /// <summary>The bucket, for <see cref="DestinationKind.S3"/>.</summary>
    [JsonPropertyName("bucket")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Bucket { get; init; }

    /// <summary>
    /// The region, for <see cref="DestinationKind.S3"/>; absent means
    /// <see cref="DefaultS3Region"/>, which is what most S3-compatible stores
    /// answer to.
    /// </summary>
    [JsonPropertyName("region")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Region { get; init; }

    /// <summary>
    /// Where in the bucket or container this destination writes, for
    /// <see cref="DestinationKind.S3"/> or <see cref="DestinationKind.AzureBlob"/>;
    /// absent means its top. Each repository lands in a folder of its own
    /// under it, as it does under a local path.
    /// </summary>
    [JsonPropertyName("prefix")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Prefix { get; init; }

    /// <summary>How requests name the bucket, for <see cref="DestinationKind.S3"/>; absent means by path.</summary>
    [JsonPropertyName("addressing")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BucketAddressing? Addressing { get; init; }

    /// <summary>The storage account, for <see cref="DestinationKind.AzureBlob"/> (ADR-0093).</summary>
    [JsonPropertyName("account")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Account { get; init; }

    /// <summary>The container in the account, for <see cref="DestinationKind.AzureBlob"/>.</summary>
    [JsonPropertyName("container")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Container { get; init; }

    /// <summary>The region requests are signed for: the declared one, or the default.</summary>
    [JsonIgnore]
    public string EffectiveRegion => Region ?? DefaultS3Region;

    /// <summary>
    /// The declared failure domain (FR-SNP-007, ADR-0018 Amendment 2) — only
    /// the user knows where the NAS actually sits. Absent, the default is
    /// derived by kind: a local path by device-identity comparison
    /// (same-volume or same-machine, never further), a peer <c>same-site</c>
    /// — a LAN friend does not survive the house fire, so calling one
    /// independent is a declaration, not an assumption — and a cloud kind
    /// <c>independent</c>.
    /// </summary>
    [JsonPropertyName("failure_domain")]
    public FailureDomain? FailureDomain { get; init; }

    /// <summary>
    /// Whether this destination must prove possession (FR-VER-006). Absent
    /// means <see cref="VerificationPolicy.Required"/>: the safe answer is the
    /// one you get by not thinking about it.
    /// </summary>
    [JsonPropertyName("verification")]
    public VerificationPolicy? Verification { get; init; }

    /// <summary>
    /// How often the deep sweep re-reads this destination's stored objects and
    /// checks them against their seals, in days. For a local path, absent
    /// takes the default; for a peer, absent means <b>never</b> — a peer's
    /// replica is re-read over its link only on a cadence written here
    /// ([ADR-0035](../../docs/adr/0035-destination-fitness.md) Amendment 2),
    /// which is the drill's rule, for the drill's reason. An object store —
    /// a bucket or a container — keeps the peer's rule, because each read
    /// there is a request its provider may charge for
    /// ([ADR-0091](../../docs/adr/0091-an-s3-compatible-destination.md)
    /// Amendment 1, [ADR-0093](../../docs/adr/0093-an-azure-blob-destination.md)).
    /// </summary>
    /// <remarks>
    /// The days rest between circuits, counted from when the last one closed.
    /// A circuit that has begun is carried on every pass, one bounded segment
    /// at a time, until every stored blob has been read ([ADR-0035](../../docs/adr/0035-destination-fitness.md)
    /// Amendment 1). This used to set how often a <i>segment</i> ran, which
    /// put a large archive's full circuit years away. Zero or negative is
    /// refused at load rather than silently meaning "never".
    /// </remarks>
    [JsonPropertyName("deep_verify_interval_days")]
    public int? DeepVerifyIntervalDays { get; init; }

    /// <summary>
    /// How long this destination may go without answering before it is
    /// warned of, in days ([ADR-0233](../../docs/adr/0233-every-set-ships-straight-to-its-destinations.md)
    /// §4). Absent takes <see cref="DefaultOfflineWarningDays"/>.
    /// </summary>
    /// <remarks>
    /// No set stages, so a set whose destinations are away backs up nothing,
    /// and each scheduled run is skipped without a failure; this is how long
    /// that may go on before its owner hears of it. Zero or negative is
    /// refused at load: it would warn of every destination at every pass.
    /// </remarks>
    [JsonPropertyName("offline_warning_days")]
    public int? OfflineWarningDays { get; init; }

    /// <summary>The days a destination naming no <see cref="OfflineWarningDays"/> may be away.</summary>
    public const int DefaultOfflineWarningDays = 7;

    /// <summary>How long this destination may go without answering before it is warned of.</summary>
    [JsonIgnore]
    public TimeSpan OfflineWarningAfter => TimeSpan.FromDays(OfflineWarningDays ?? DefaultOfflineWarningDays);

    /// <summary>
    /// How often a restore drill brings a sampled file back out of this
    /// destination's replica, in days. For a local path, absent takes the
    /// default; for a peer, absent means <b>never</b> — a peer is drilled
    /// only on a cadence written here, because the drill reads over the
    /// peer's link ([ADR-0054](../../docs/adr/0054-scheduled-restore-drills.md),
    /// Amendment 3).
    /// </summary>
    /// <remarks>
    /// Much longer than the sweep's interval because a drill is much more
    /// expensive — it rebuilds a catalogue from the replica's own index plane
    /// and writes real bytes — and because what it watches for changes far
    /// more slowly than rot does. Zero or negative is refused at load rather
    /// than silently meaning "never": a local path nobody drills is a
    /// decision, and it has to be spelled out somewhere a reader can see it.
    /// A peer's drill is the opposite default for the opposite reason — its
    /// bandwidth is somebody else's — so there the absence is the decision.
    /// </remarks>
    [JsonPropertyName("drill_interval_days")]
    public int? DrillIntervalDays { get; init; }

    /// <summary>
    /// The most of a new backup's blobs one pass proves at this destination
    /// ([ADR-0199](../../docs/adr/0199-a-backup-is-proven-at-each-destination-it-lands-at.md)
    /// Amendment 13). Absent takes <see cref="DefaultNewBackupProofShare"/>.
    /// </summary>
    /// <remarks>
    /// Each blob proven is a few ranged reads where it sits, so a larger
    /// share proves a first backup of many thousands of blobs in fewer
    /// passes at the cost of more reads in each, and a smaller one spreads
    /// them over more passes, which a store charging by the request or a
    /// peer on a slow link may want. Zero or negative is refused at load: a
    /// pass that proved none would keep the destination due with the proof
    /// never moving on.
    /// </remarks>
    [JsonPropertyName("new_backup_proof_share")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? NewBackupProofShare { get; init; }

    /// <summary>
    /// The most of a new backup's blobs one pass proves at a destination that
    /// states no <see cref="NewBackupProofShare"/>. A daily backup adds a
    /// handful and is proven by the pass that sends it; a first backup of
    /// many thousands is proven over the passes after it.
    /// </summary>
    public const int DefaultNewBackupProofShare = 256;

    /// <summary>
    /// How many keys a pass's rotating sample asks about at this destination
    /// ([ADR-0035](../../docs/adr/0035-destination-fitness.md) §5,
    /// Amendment 4), the newest record among them. Absent takes
    /// <see cref="DefaultRotationSample"/>.
    /// </summary>
    /// <remarks>
    /// A larger sample reaches every key sooner at the cost of more reads
    /// each pass; a smaller one spreads them thinner, which a store charging
    /// by the request or a peer on a slow link may want. A store's and a
    /// peer's random share is drawn from it. Zero or negative is refused at
    /// load: a pass that asked about nothing would stamp the destination
    /// verified on no answer.
    /// </remarks>
    [JsonPropertyName("rotation_sample")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RotationSample { get; init; }

    /// <summary>
    /// How many keys a pass's rotating sample asks about at a destination
    /// that states no <see cref="RotationSample"/>: few enough that
    /// verification stays cheap enough to run every sync.
    /// </summary>
    public const int DefaultRotationSample = 16;

    /// <summary>
    /// The destination's priority (ADR-0047): among waiting transfers of the
    /// same initiation, higher ships first, and a prioritised backup writes
    /// to its destinations in this order. Absent means 0; a set's reference
    /// may override it for that set alone.
    /// </summary>
    [JsonPropertyName("priority")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Priority { get; init; }

    /// <summary>
    /// The rate background work may move bytes to or from this destination at
    /// — the network limit of NFR-PERF-013 (ADR-0074), e.g. <c>2 MiB/s</c>.
    /// **Absent means unlimited**, which is what every file written before
    /// schema 7 says by not mentioning it.
    /// </summary>
    /// <remarks>
    /// Per destination, because the operator knows which link is slow or
    /// shared and an installation-wide cap would also throttle a drive on the
    /// desk. It paces everything background work moves to or from here — the
    /// fan-out's copy or push, a direct-ship capture's writes, the deep
    /// sweep's reads, a drill's — through one limiter every such job shares,
    /// and never anything a person started.
    /// </remarks>
    [JsonPropertyName("transfer_limit")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TransferLimit { get; init; }

    /// <summary>
    /// The parsed transfer limit, or null for none. Validation has already
    /// refused a defective one on a loaded configuration.
    /// </summary>
    [JsonIgnore]
    public ByteRate? EffectiveTransferLimit =>
        TransferLimit is { } text && ByteRate.TryParse(text, out var rate, out _) ? rate : null;

    /// <summary>True unless this destination was knowingly excused from proving itself.</summary>
    [JsonIgnore]
    public bool RequiresVerification => (Verification ?? VerificationPolicy.Required) == VerificationPolicy.Required;

    /// <summary>The peer fingerprint's length: 16 bytes of lowercase unpadded base32.</summary>
    private static readonly int FingerprintCharacters = Base32.GetEncodedLength(16);

    /// <summary>
    /// What is wrong with this destination's address, in one sentence, or null
    /// when nothing is. Syntax only — no name resolution, no disk, no dialling.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Deliberately <b>not</b> a validation rule. <c>ServiceRuntime.Configuration</c>
    /// re-reads and re-validates <c>config.json</c> on every property access,
    /// several times per scheduler pass, so a throw here would stop every set
    /// backing up and stop <c>status</c> answering — over one mistyped
    /// character in one destination that some other set does not even use.
    /// Today a bad endpoint degrades exactly one <c>(set, destination)</c> pair
    /// at its first sync. This keeps that blast radius and only moves the
    /// discovery earlier: the defect is reported wherever the destination is
    /// reported, before anything has counted on it.
    /// </para>
    /// <para>
    /// Nothing here touches the world, because this is read on the same hot
    /// path the validation is.
    /// </para>
    /// </remarks>
    [JsonIgnore]
    public string? AddressDefect => Kind switch
    {
        DestinationKind.LocalPath => LocalPathDefect(),
        DestinationKind.Peer => PeerDefect(),
        DestinationKind.S3 => S3Defect(),
        DestinationKind.AzureBlob => AzureBlobDefect(),
        _ => null,
    };

    private string? LocalPathDefect()
    {
        if (Path is not { Length: > 0 } path)
        {
            // Validation already refuses this; reaching it means the record was
            // built in code rather than loaded, and silence would be worse.
            return "no path is declared.";
        }

        return System.IO.Path.IsPathRooted(path)
            ? null
            // A relative path resolves against whatever directory the service
            // happens to have been started in, which is not a place anybody
            // chose to keep backups.
            : $"path '{path}' is relative; a destination must name an absolute path.";
    }

    private string? PeerDefect()
    {
        if (Fingerprint is not { Length: > 0 } fingerprint || Endpoint is not { Length: > 0 } endpoint)
        {
            return "no fingerprint or endpoint is declared.";
        }

        Span<byte> decoded = stackalloc byte[32];
        if (fingerprint.Length != FingerprintCharacters
            || !Base32.TryDecode(fingerprint, decoded, out _))
        {
            return $"fingerprint '{fingerprint}' is not {FingerprintCharacters} characters of base32 — "
                + "copy it from the peer's `pairings` output.";
        }

        // Shared with the dialling path so the two cannot disagree about what
        // a valid endpoint is — they once both accepted `fe80::1` as host
        // `fe80:` on port 1.
        return PeerEndpoint.TryParse(endpoint, out _, out _, out var defect) ? null : defect;
    }

    /// <summary>What is wrong with an S3-compatible destination's address, or null when nothing is.</summary>
    /// <remarks>
    /// The provider makes the same checks when it opens the store, and
    /// <c>Hosts.Tests/S3DestinationTests</c> holds the two to the same
    /// answers: this project knows no provider, so the rule is written twice
    /// and pinned once.
    /// </remarks>
    private string? S3Defect()
    {
        if (Endpoint is not { Length: > 0 } endpoint || Bucket is not { Length: > 0 } bucket)
        {
            return "no endpoint or bucket is declared.";
        }

        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("https" or "http")
            || uri.UserInfo.Length > 0
            || uri.AbsolutePath != "/"
            || uri.Query.Length > 0
            || uri.Fragment.Length > 0)
        {
            return $"endpoint '{endpoint}' is not a base URL — give a scheme, a host and, where it is not the "
                + "scheme's own, a port, such as https://objects.example.net.";
        }

        if (uri.Scheme == "http" && !uri.IsLoopback)
        {
            // The objects are sealed already; their keys, their sizes and the
            // access key id are not, and a store across a network is reached
            // through whoever is in between.
            return $"endpoint '{endpoint}' is not https; only a store on this machine is spoken to in clear.";
        }

        if (bucket.Length is < 3 or > 63
            || !bucket.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '-')
            || !char.IsAsciiLetterOrDigit(bucket[0])
            || !char.IsAsciiLetterOrDigit(bucket[^1]))
        {
            return $"'{bucket}' is not a bucket name: 3 to 63 lowercase letters, digits, dots and hyphens, "
                + "starting and ending with a letter or a digit.";
        }

        // A suffix the API keeps for directory buckets, whose listings keep
        // neither the key order nor the resume a listing promises.
        if (bucket.EndsWith("--x-s3", StringComparison.Ordinal))
        {
            return $"'{bucket}' is a directory bucket, which lists its objects out of key order and cannot resume a "
                + "listing after a key; use a general purpose bucket for this destination.";
        }

        if (Region is { } region
            && (region.Length == 0 || !region.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-')))
        {
            return $"'{region}' is not a region: lowercase letters, digits and hyphens, such as us-east-1.";
        }

        return Prefix is not { } prefix
            || (prefix.Length <= 512 && prefix.Split('/').All(component =>
                component.Length is > 0 and <= 255
                && component[0] != '.'
                && component.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '_' or '-')))
            ? null
            : $"'{prefix}' is not a prefix: folders of lowercase letters, digits, dots, underscores and hyphens, "
                + "separated by '/', none starting with a dot.";
    }

    /// <summary>What is wrong with an Azure Blob destination's address, or null when nothing is.</summary>
    /// <remarks>
    /// The provider makes the same checks when it opens the store, and
    /// <c>Hosts.Tests/AzureBlobDestinationTests</c> holds the two to the same
    /// answers, for the reason the S3-compatible rule is written twice.
    /// </remarks>
    private string? AzureBlobDefect()
    {
        if (Account is not { Length: > 0 } account || Container is not { Length: > 0 } container)
        {
            return "no account or container is declared.";
        }

        if (account.Length is < 3 or > 24 || !account.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9')))
        {
            return $"'{account}' is not a storage account name: 3 to 24 lowercase letters and digits.";
        }

        if (Endpoint is { } endpoint)
        {
            if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
                || uri.Scheme is not ("https" or "http")
                || uri.UserInfo.Length > 0
                || uri.Query.Length > 0
                || uri.Fragment.Length > 0
                || uri.AbsolutePath.Trim('/') is var path && path.Length > 0 && path != account)
            {
                return $"endpoint '{endpoint}' is not the account's blob endpoint — give a scheme, a host and, where "
                    + "it is not the scheme's own, a port, and at most the account's name as its path.";
            }

            if (uri.Scheme == "http" && !uri.IsLoopback)
            {
                // The blobs are sealed already; their names, their sizes and
                // the account are not, and a store across a network is
                // reached through whoever is in between.
                return $"endpoint '{endpoint}' is not https; only a store on this machine is spoken to in clear.";
            }
        }

        if (container.Length is < 3 or > 63
            || !container.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-')
            || !char.IsAsciiLetterOrDigit(container[0])
            || !char.IsAsciiLetterOrDigit(container[^1])
            || container.Contains("--", StringComparison.Ordinal))
        {
            return $"'{container}' is not a container name: 3 to 63 lowercase letters, digits and hyphens, starting "
                + "with a letter or a digit, with no two hyphens together and none at the end.";
        }

        return Prefix is not { } prefix
            || (prefix.Length <= 512 && prefix.Split('/').All(component =>
                component.Length is > 0 and <= 255
                && component[0] != '.'
                && component.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '_' or '-')))
            ? null
            : $"'{prefix}' is not a prefix: folders of lowercase letters, digits, dots, underscores and hyphens, "
                + "separated by '/', none starting with a dot.";
    }
}

/// <summary>
/// A retention policy: which snapshots stay protected (architecture 07 §2).
/// Declared per set, optionally overridden per destination reference
/// (FR-GC-010). Selection only — nothing here deletes anything.
/// </summary>
public sealed record RetentionConfiguration
{
    /// <summary>Keep one snapshot per day for this many days.</summary>
    [JsonPropertyName("keep_daily")]
    public int? KeepDaily { get; init; }

    /// <summary>Keep one snapshot per week for this many weeks.</summary>
    [JsonPropertyName("keep_weekly")]
    public int? KeepWeekly { get; init; }

    /// <summary>Keep one snapshot per month for this many months.</summary>
    [JsonPropertyName("keep_monthly")]
    public int? KeepMonthly { get; init; }

    /// <summary>Keep at least this many snapshots regardless of age — the floor the other rules cannot override (07 §2).</summary>
    [JsonPropertyName("min_generations")]
    public int? MinGenerations { get; init; }

    /// <summary>
    /// How many days retention may be deferred while a destination has not
    /// received an expiring snapshot, before the gap is raised as a warning
    /// (FR-GC-009, ADR-0011 Amendment 2). Default 30.
    /// </summary>
    [JsonPropertyName("deferral_days")]
    public int? DeferralDays { get; init; }

    /// <summary>
    /// How many days a file deleted from the sources stays restorable
    /// (FR-GC-014, ADR-0094): the newest snapshot still holding it is kept
    /// for this long after the first snapshot without it. It only ever keeps
    /// more, so alone it is no rule and deletes nothing.
    /// </summary>
    [JsonPropertyName("keep_deleted_days")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? KeepDeletedDays { get; init; }

    /// <summary>Whether every declared value is positive; a zero rule is a typo, not a policy.</summary>
    [JsonIgnore]
    public bool IsValid =>
        KeepDaily is null or > 0 && KeepWeekly is null or > 0 &&
        KeepMonthly is null or > 0 && MinGenerations is null or > 0 && DeferralDays is null or > 0
        && KeepDeletedDays is null or > 0;
}

/// <summary>
/// A backup set's reference to a declared destination: the plain string
/// <c>"usb-vault"</c> in JSON, or <c>{ "ref": "usb-vault", "retention": … }</c>
/// when the destination follows its own retention policy for this set.
/// </summary>
[JsonConverter(typeof(SetDestinationReferenceConverter))]
public sealed record SetDestinationReference
{
    /// <summary>The name of the declared destination.</summary>
    public required string Ref { get; init; }

    /// <summary>The per-destination retention override, when one applies (FR-GC-010).</summary>
    public RetentionConfiguration? Retention { get; init; }

    /// <summary>
    /// This set's override of the destination's own priority (ADR-0047);
    /// null defers to the destination's declaration.
    /// </summary>
    public int? Priority { get; init; }

    /// <summary>
    /// The effective transfer priority of a <c>(set, destination)</c> pair
    /// (ADR-0047): the set's override, else the destination's declaration,
    /// else 0. One resolution rule, shared, so ship order, restore-read
    /// order and the transfer queue can never disagree about which copy
    /// comes first.
    /// </summary>
    /// <param name="reference">The set's reference to the destination, when the set holds one.</param>
    /// <param name="destination">The destination's declaration, when it resolves.</param>
    /// <returns>The priority the pair's work carries.</returns>
    public static int EffectivePriority(SetDestinationReference? reference, DestinationConfiguration? destination) =>
        reference?.Priority ?? destination?.Priority ?? 0;
}

/// <summary>
/// Reads a reference from either form and writes the shortest one that holds
/// the content. Unknown fields are rejected here for the same reason the
/// configuration rejects them everywhere: a typo'd field name silently
/// ignored is behaviour that silently never happens.
/// </summary>
internal sealed class SetDestinationReferenceConverter : JsonConverter<SetDestinationReference>
{
    public override SetDestinationReference Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            return new SetDestinationReference { Ref = reader.GetString()! };
        }

        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException(Strings.SetDestinationReferenceConverter_NameOrObject);
        }

        string? name = null;
        RetentionConfiguration? retention = null;
        int? priority = null;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var property = reader.GetString();
            reader.Read();
            switch (property)
            {
                case "ref":
                    name = reader.GetString();
                    break;
                case "retention":
                    retention = JsonSerializer.Deserialize<RetentionConfiguration>(ref reader, options);
                    break;
                case "priority":
                    priority = reader.GetInt32();
                    break;
                default:
                    throw new JsonException(Strings.FormatSetDestinationReferenceConverter_NoSuchField(property));
            }
        }

        return name is null
            ? throw new JsonException(Strings.SetDestinationReferenceConverter_NamesNoRef)
            : new SetDestinationReference { Ref = name, Retention = retention, Priority = priority };
    }

    public override void Write(Utf8JsonWriter writer, SetDestinationReference value, JsonSerializerOptions options)
    {
        if (value is { Retention: null, Priority: null })
        {
            writer.WriteStringValue(value.Ref);
            return;
        }

        writer.WriteStartObject();
        writer.WriteString("ref", value.Ref);
        if (value.Retention is not null)
        {
            writer.WritePropertyName("retention");
            JsonSerializer.Serialize(writer, value.Retention, options);
        }

        if (value.Priority is { } priority)
        {
            writer.WriteNumber("priority", priority);
        }

        writer.WriteEndObject();
    }
}
