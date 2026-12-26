using Bodu;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using FallbackPlan.Domain;
using FallbackPlan.Domain.Identifiers;
using FallbackPlan.Repository;
using FallbackPlan.Repository.Format.Manifests;
using FallbackPlan.Repository.Packing;
using FallbackPlan.Restore.Resources;
using FallbackPlan.Domain.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FallbackPlan.Restore;

/// <summary>
/// What a restore as a whole achieved (FR-RST-004; architecture 08 §3).
/// </summary>
/// <remarks>
/// A boolean cannot carry this. It was one, computed as "nothing failed",
/// which made a restore that skipped every symlink and special file report
/// itself complete — while architecture 08 §3 says a restore that recovered
/// 9 999 of 10 000 files is a failed restore that recovered 9 999 files.
/// </remarks>
public enum RestoreOutcome
{
    /// <summary>Every required item was restored and verified.</summary>
    Complete = 0,

    /// <summary>Nothing failed, but a required item was not materialised.</summary>
    Partial = 1,

    /// <summary>At least one required item could not be restored.</summary>
    Failed = 2,

    /// <summary>The operator stopped it.</summary>
    Cancelled = 3,
}

/// <summary>
/// Where restored historical content lands (FR-RST-006; architecture 08 §3.1).
/// </summary>
/// <remarks>
/// A snapshot may contain malware that was present when it was captured, and
/// restoring it is what the user asked for. Restoring it *into the live tree
/// by default* is not — that is a decision a person should make deliberately,
/// not one that happens because they pressed Enter.
/// </remarks>
public enum RestoreDestinationMode
{
    /// <summary>
    /// Under a quarantine directory inside the chosen output, so nothing
    /// unscanned lands where the system will run it. The default.
    /// </summary>
    Quarantine = 0,

    /// <summary>Directly into the chosen output — the operator asked for this explicitly.</summary>
    InPlace = 1,
}

/// <summary>What to do about a file already sitting at a restore destination.</summary>
/// <remarks>
/// <b>This is not architecture 08 §3.1's quarantine control</b>, and the two
/// were conflated. §3.1 is about where *restored historical content* lands —
/// unscanned content from an old snapshot should not be dropped into a live
/// tree by default. This is about what happens to a file that is already
/// there, which is a different question with a different answer.
/// </remarks>
public enum ExistingDestinationPolicy
{
    /// <summary>Move it aside into the displaced store, then restore. The default.</summary>
    Preserve = 0,

    /// <summary>Leave it, and record the item as failed.</summary>
    Fail = 1,

    /// <summary>Overwrite it. Destructive, and never the default.</summary>
    Replace = 2,

    /// <summary>
    /// Leave it, and write the restored copy beside it as
    /// <c>name (restored 2026-08-18).ext</c> (ADR-0041). The live file is
    /// untouched and nothing is displaced; the receipt item records where
    /// the copy landed.
    /// </summary>
    WriteBeside = 3,
}

/// <summary>One item's outcome in the receipt.</summary>
public sealed record ReceiptItem
{
    [JsonPropertyName("path")]
    public required string Path { get; init; }

    [JsonPropertyName("outcome")]
    public required string Outcome { get; init; }

    [JsonPropertyName("bytes")]
    public required ulong Bytes { get; init; }

    [JsonPropertyName("detail")]
    public string? Detail { get; init; }

    /// <summary>
    /// Where the content actually landed when it is not <see cref="Path"/> —
    /// the beside-suffixed name under
    /// <see cref="ExistingDestinationPolicy.WriteBeside"/>. Null when the
    /// item landed at its own path.
    /// </summary>
    [JsonPropertyName("written_as")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WrittenAs { get; init; }

    /// <summary>
    /// The copies other than the restore's own store that this item's
    /// content or manifest was read from (FR-RST-007), each because the
    /// copies tried before it would not serve, and each record verified as
    /// the own store's would have been. Null when the own store served all of
    /// it.
    /// </summary>
    [JsonPropertyName("read_from")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? ReadFrom { get; init; }

    /// <summary>
    /// The copies this item was read around because they held it damaged or
    /// would not read it, each with what was wrong. Null when every copy
    /// passed over simply did not hold it — a destination not yet caught
    /// up — which is nothing to warn
    /// about.
    /// </summary>
    [JsonPropertyName("read_around")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? ReadAround { get; init; }

    /// <summary>
    /// The metadata captured with this item that the target did not get
    /// back, in the format's order: <c>modified_at</c>, <c>created_at</c>,
    /// <c>accessed_at</c>, <c>posix_mode</c>, <c>owner</c>, <c>group</c>,
    /// <c>security_descriptor</c>, <c>extended_attributes</c>,
    /// <c>alternate_streams</c>, <c>file_attributes</c> (FR-RST-004;
    /// ADR-0083). Null when nothing captured was left out. Recorded for each
    /// item the run landed. The outcome does not change for metadata alone,
    /// because the content landed and verified; the plan declared this
    /// beforehand, and this says where.
    /// </summary>
    [JsonPropertyName("not_applied")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? NotApplied { get; init; }

    /// <summary>
    /// The item this one shares a file with: the first name of its hard-link
    /// group the run landed, which this name is now a further name for
    /// (FR-RST-004; ADR-0102). Null for a file that is one of no group, for a
    /// group's first name, and for a name restored as a file of its own,
    /// whose detail says why.
    /// </summary>
    [JsonPropertyName("linked_to")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LinkedTo { get; init; }

    /// <summary>
    /// Whether the file was already at its destination holding the
    /// snapshot's content, its length and its whole-file hash both, when a
    /// resumed run reached it, and was left as it stood: not moved aside, not
    /// written again, and nothing of its content read (FR-RST-008;
    /// ADR-0109). Its captured metadata was applied again. Written only when
    /// true.
    /// </summary>
    [JsonPropertyName("found_in_place")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FoundInPlace { get; init; }

    /// <summary>
    /// Where a resumed run resumed the file: how many of its bytes it took up
    /// from the part an earlier run had assembled, each segment proved, and
    /// did not read again (FR-RST-008; ADR-0129, ADR-0130). Written only when
    /// some were.
    /// </summary>
    [JsonPropertyName("resumed_at")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ulong ResumedAt { get; init; }

    /// <summary>
    /// What the backup said of the file, where the version the snapshot holds
    /// of it is one backed up before, standing in for one its backup could
    /// not fetch from its cloud provider (FR-RST-004; ADR-0185 Amendment 3,
    /// ADR-0194 Amendment 1): why it was not fetched, and when the version
    /// restored was last modified. Written only for such a file.
    /// </summary>
    [JsonPropertyName("earlier_version")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EarlierVersion { get; init; }
}

/// <summary>
/// The machine-readable restore receipt (FR-RST-004/005; ADR-0026
/// §Decision 10): a versioned client-domain JSON document accounting for
/// <b>every planned item</b> — restored, skipped, or failed, with the
/// quarantine ledger — so "the restore succeeded" is a checkable claim,
/// never an impression.
/// </summary>
public sealed record RestoreReceipt
{
    /// <summary>The current receipt schema version.</summary>
    /// <remarks>
    /// Version 2 replaced the <c>complete</c> boolean with <c>outcome</c>.
    /// The boolean is not carried alongside it: a reader that understood the
    /// old field would have read <c>true</c> for a partial restore, which is
    /// the defect, so leaving it present would preserve the lie for exactly
    /// the readers most likely to trust it. Version 3 added the
    /// <c>degraded</c> item outcome (RR-6): a file whose alternate data
    /// streams were captured and not written back is not <c>restored</c>,
    /// and a run containing one is not <c>Complete</c>. Version 4 added the
    /// optional per-item <c>written_as</c> (ADR-0041): under the write-beside
    /// policy the content lands at a suffixed name, and a receipt that could
    /// not say where would fail the only question it exists to answer.
    /// Version 5 added the optional per-item <c>read_from</c> and
    /// <c>read_around</c> (FR-RST-007): a file read from another copy,
    /// because the copy it was first read from would not serve, says where its
    /// bytes came from and what was wrong with the copies passed over.
    /// Version 6 added the optional per-item <c>not_applied</c> (FR-RST-004,
    /// ADR-0083): the captured metadata the target did not get back, which
    /// architecture 06 §3 always said the receipt records and which it had
    /// never once written. Version 7 added the optional per-item
    /// <c>linked_to</c> (ADR-0102): a hard-link group's later names are links
    /// to the file its first name landed as, and say which. Version 8 added
    /// the optional per-item <c>found_in_place</c> (ADR-0109): a resumed run
    /// leaves a file an earlier run landed as it stands, and a receipt that
    /// said it restored the file would not say this run never wrote it.
    /// Version 9 added the optional <c>set</c> (ADR-0126): a receipt read
    /// back long after its run said which snapshot it restored, and only a
    /// hex identifier said whose. Version 10 added the optional
    /// <c>set_id</c> (ADR-0127): a set's name can pass to another set, and
    /// its files are shown only to the passphrase of the set they are.
    /// Version 11 added the optional per-item <c>resumed_at</c> (ADR-0130):
    /// a file a resume took up from its part was written by this run, but not
    /// all of it was read again, and a receipt that said nothing of it would
    /// not say where the run picked it up.
    /// Version 12 added the optional per-item <c>earlier_version</c> and
    /// <c>earlier_versions_unread</c> (ADR-0194 Amendment 1): a file whose
    /// version is one backed up before, standing in for one its backup could
    /// not fetch, was restored as that version, which its plan said and its
    /// receipt, read back long after, did not.
    /// Version 13 added the optional <c>read_bytes</c> and <c>copies_read</c>
    /// (ADR-0075 Amendment 6): what the run read, in all and from each of the
    /// set's other copies, which its result said once and a receipt read back
    /// long after did not.
    /// Version 14 added the optional <c>language</c> (ADR-0238 Amendment 4):
    /// the language its run said its items in, which a reader in another
    /// language needs to mark what each item says and which nothing else in a
    /// receipt read back long after tells.
    /// </remarks>
    public const int CurrentSchemaVersion = 14;

    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    [JsonPropertyName("schema_version")]
    public required int SchemaVersion { get; init; }

    [JsonPropertyName("snapshot_id")]
    public required string SnapshotId { get; init; }

    [JsonPropertyName("started_at")]
    public required ulong StartedAt { get; init; }

    [JsonPropertyName("completed_at")]
    public required ulong CompletedAt { get; init; }

    [JsonPropertyName("items")]
    public required IReadOnlyList<ReceiptItem> Items { get; init; }

    /// <summary>Paths whose existing file was moved aside to make room.</summary>
    [JsonPropertyName("displaced")]
    public required IReadOnlyList<string> Displaced { get; init; }

    /// <summary>
    /// Where content was actually written — the quarantine directory, or the
    /// operator's chosen output when they asked for in place.
    /// </summary>
    /// <remarks>
    /// Recorded because "restored to /home/ana/recovered" and "restored to
    /// /home/ana/recovered/.fbp-quarantine/&lt;run&gt;" are different claims,
    /// and a receipt that cannot tell them apart cannot answer the only
    /// question that matters after a restore: where are my files.
    /// </remarks>
    [JsonPropertyName("written_to")]
    public required string WrittenTo { get; init; }

    /// <summary>What the restore as a whole achieved.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<RestoreOutcome>))]
    [JsonPropertyName("outcome")]
    public required RestoreOutcome Outcome { get; init; }

    /// <summary>
    /// The name of the set whose snapshot the run restored, as the run knew
    /// it (ADR-0126). Null where it knew none, and in a receipt kept before
    /// schema 9.
    /// </summary>
    [JsonPropertyName("set")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Set { get; init; }

    /// <summary>
    /// The identity of the set <see cref="Set"/> names, as 32 hex digits
    /// (ADR-0127), which a rename does not change. Null where the run knew no
    /// set, and in a receipt kept before schema 10.
    /// </summary>
    [JsonPropertyName("set_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SetId { get; init; }

    /// <summary>
    /// Whether the snapshot's manifest or its failures would not read, or the
    /// run was stopped before it read them, so no item could be said to be a
    /// version backed up before though some may be (ADR-0194 Amendment 1).
    /// Written only when true.
    /// </summary>
    [JsonPropertyName("earlier_versions_unread")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool EarlierVersionsUnread { get; init; }

    /// <summary>
    /// Every byte the run's stores gave it, the store it restored from and
    /// each other copy alike (ADR-0075 Amendment 6). Null where the run did
    /// not count it, as a direct-mode run does not, and in a receipt kept
    /// before schema 13.
    /// </summary>
    [JsonPropertyName("read_bytes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ReadBytes { get; init; }

    /// <summary>
    /// Each of the set's other copies the run read from, with the blobs it
    /// served a record from and every byte its store gave the run (ADR-0075
    /// Amendment 6). Null where it read from no other copy, where the run did
    /// not count, and in a receipt kept before schema 13.
    /// </summary>
    [JsonPropertyName("copies_read")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ReceiptCopyRead>? CopiesRead { get; init; }

    /// <summary>
    /// The language its run said each item's detail and what it read around
    /// in (ADR-0238 Amendment 4): the language of the words it said them in,
    /// as <see cref="SaidLanguage"/> names it, not the culture it was asked
    /// in. An item's earlier version says what its backup said, which this
    /// does not name. Null in a receipt kept before schema 14.
    /// </summary>
    [JsonPropertyName("language")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Language { get; init; }

    /// <summary>The receipt as indented JSON.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, SerializerOptions);

    /// <summary>
    /// Keeps the receipt as its run's own file, <c>{runId}.json</c>, under
    /// <paramref name="receiptsDirectory"/> (FR-RST-004, ADR-0122): written
    /// whole beside its place and moved there, so a reader never meets half
    /// of one, and a receipt kept again under its run replaces the last.
    /// </summary>
    /// <param name="receiptsDirectory">Where a state directory keeps restore receipts.</param>
    /// <param name="runId">The run's sixteen lowercase hex digits.</param>
    /// <returns>Where the receipt was kept.</returns>
    public string Keep(string receiptsDirectory, string runId)
    {
        Directory.CreateDirectory(receiptsDirectory);
        var path = Path.Combine(receiptsDirectory, $"{runId}.json");
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, ToJson());
        File.Move(temporary, path, overwrite: true);
        return path;
    }

    /// <summary>
    /// Whether <paramref name="name"/> is a run's: sixteen lowercase hex
    /// digits, as every run is named and its receipt kept.
    /// </summary>
    /// <param name="name">What names the run.</param>
    /// <returns>Whether it does.</returns>
    public static bool IsRunName(string name)
    {
        ThrowHelper.ThrowIfNull(name);
        return name.Length == 16
            && name.All(character => char.IsAsciiDigit(character) || character is >= 'a' and <= 'f');
    }

    /// <summary>
    /// The receipts kept under <paramref name="receiptsDirectory"/>, newest
    /// first by when each run ended (FR-RST-004, ADR-0124), each read as it
    /// was kept.
    /// </summary>
    /// <param name="receiptsDirectory">Where a state directory keeps restore receipts.</param>
    /// <returns>Each run's kept receipt, or why its file does not read as one.</returns>
    /// <remarks>
    /// Only a run's own file is read, named by the run and <c>.json</c>: a
    /// receipt half-written beside its place, the peers' receipts in the
    /// folders beside, and anything else left there are passed over. A run's
    /// file that does not read as a receipt is answered with why, placed by
    /// when it was written, so that it neither hides the rest nor is lost
    /// among them.
    /// </remarks>
    public static IReadOnlyList<KeptRestoreReceipt> ReadKept(string receiptsDirectory)
    {
        ThrowHelper.ThrowIfNull(receiptsDirectory);
        if (!Directory.Exists(receiptsDirectory))
        {
            return [];
        }

        var kept = new List<(ulong EndedAt, KeptRestoreReceipt Kept)>();
        foreach (var path in Directory.EnumerateFiles(receiptsDirectory))
        {
            var run = Path.GetFileNameWithoutExtension(path);
            if (!string.Equals(Path.GetExtension(path), ".json", StringComparison.Ordinal) || !IsRunName(run))
            {
                continue;
            }

            var entry = Read(path, run);
            var endedAt = entry.Receipt?.CompletedAt
                ?? (ulong)Math.Max(0L, new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeMilliseconds());
            kept.Add((endedAt, entry));
        }

        return
        [
            .. kept
                .OrderByDescending(entry => entry.EndedAt)
                .ThenBy(entry => entry.Kept.Run, StringComparer.Ordinal)
                .Select(entry => entry.Kept),
        ];
    }

    /// <summary>
    /// The receipt <paramref name="run"/> kept under
    /// <paramref name="receiptsDirectory"/>, read alone (ADR-0127), or null
    /// where it kept none there.
    /// </summary>
    /// <param name="receiptsDirectory">Where a state directory keeps restore receipts.</param>
    /// <param name="run">The run.</param>
    /// <returns>
    /// The run's kept receipt, or why its file does not read as one; null where
    /// there is no file, and where <paramref name="run"/> is not a run's name,
    /// which is never joined to a path.
    /// </returns>
    public static KeptRestoreReceipt? ReadKept(string receiptsDirectory, string run)
    {
        ThrowHelper.ThrowIfNull(receiptsDirectory);
        if (!IsRunName(run))
        {
            return null;
        }

        var path = Path.Combine(receiptsDirectory, $"{run}.json");
        return File.Exists(path) ? Read(path, run) : null;
    }

    /// <summary>
    /// Lets the receipt <paramref name="run"/> kept under
    /// <paramref name="receiptsDirectory"/> go (ADR-0139): its file is
    /// removed, and every other run's stays.
    /// </summary>
    /// <param name="receiptsDirectory">Where a state directory keeps restore receipts.</param>
    /// <param name="run">The run.</param>
    /// <returns>
    /// Whether it kept one there to let go; never where <paramref name="run"/>
    /// is not a run's name, which is never joined to a path.
    /// </returns>
    public static bool LetGo(string receiptsDirectory, string run)
    {
        ThrowHelper.ThrowIfNull(receiptsDirectory);
        if (!IsRunName(run))
        {
            return false;
        }

        var path = Path.Combine(receiptsDirectory, $"{run}.json");
        if (!File.Exists(path))
        {
            return false;
        }

        File.Delete(path);
        return true;
    }

    /// <summary>
    /// Lets every run's receipt kept under <paramref name="receiptsDirectory"/>
    /// go at once (ADR-0161): each run's own file is removed, and nothing else
    /// kept there is touched. A file not removed is answered with why, and the
    /// rest are removed regardless.
    /// </summary>
    /// <param name="receiptsDirectory">Where a state directory keeps restore receipts.</param>
    /// <returns>Each run whose receipt was kept there, by name, with why it was not removed where it was not.</returns>
    public static IReadOnlyList<LetGoRestoreReceipt> LetGoAll(string receiptsDirectory)
    {
        ThrowHelper.ThrowIfNull(receiptsDirectory);
        if (!Directory.Exists(receiptsDirectory))
        {
            return [];
        }

        var outcomes = new List<LetGoRestoreReceipt>();
        foreach (var path in Directory.EnumerateFiles(receiptsDirectory).Order(StringComparer.Ordinal))
        {
            var run = Path.GetFileNameWithoutExtension(path);
            if (!string.Equals(Path.GetExtension(path), ".json", StringComparison.Ordinal) || !IsRunName(run))
            {
                continue;
            }

            try
            {
                File.Delete(path);
                outcomes.Add(new LetGoRestoreReceipt(run, Problem: null));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                outcomes.Add(new LetGoRestoreReceipt(run, exception.Message));
            }
        }

        return outcomes;
    }

    private static KeptRestoreReceipt Read(string path, string run)
    {
        RestoreReceipt? receipt = null;
        string? problem;
        try
        {
            receipt = JsonSerializer.Deserialize<RestoreReceipt>(AtomicFile.ReadAllText(path));
            problem = receipt is null ? Strings.RestoreExecutor_ReceiptEmpty : null;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            problem = exception.Message;
        }

        return new KeptRestoreReceipt(run, path, receipt, problem);
    }
}

/// <summary>What a run read from one of the set's other copies, as its receipt keeps it (ADR-0075 Amendment 6).</summary>
/// <param name="Copy">The copy, named as the set declares its destination.</param>
/// <param name="Blobs">How many blobs it served a record from.</param>
/// <param name="ReadBytes">Every byte its store gave the run.</param>
public sealed record ReceiptCopyRead(
    [property: JsonPropertyName("copy")] string Copy,
    [property: JsonPropertyName("blobs")] long Blobs,
    [property: JsonPropertyName("read_bytes")] long ReadBytes);

/// <summary>A run's receipt as every one was let go (ADR-0161).</summary>
/// <param name="Run">The run.</param>
/// <param name="Problem">Why its file was not removed, where it was not.</param>
public sealed record LetGoRestoreReceipt(string Run, string? Problem);

/// <summary>
/// A restore receipt as a state directory keeps it (FR-RST-004, ADR-0124):
/// under its run's name, read back as it was kept.
/// </summary>
/// <param name="Run">The run it is kept under.</param>
/// <param name="Path">The file it is kept in.</param>
/// <param name="Receipt">The receipt, or null where the file does not read as one.</param>
/// <param name="Problem">Why the file does not read as a receipt, or null where it does.</param>
public sealed record KeptRestoreReceipt(string Run, string Path, RestoreReceipt? Receipt, string? Problem);

/// <summary>Executor switches.</summary>
public sealed record RestoreExecutionOptions
{
    /// <summary>Where restored content lands (FR-RST-006).</summary>
    /// <remarks>
    /// Defaults to <see cref="RestoreDestinationMode.Quarantine"/>. This is a
    /// different control from <see cref="ExistingDestination"/> and the two
    /// were once conflated: this one is about where the restored file goes,
    /// that one is about what happens to a file already there.
    /// </remarks>
    public RestoreDestinationMode DestinationMode { get; init; } = RestoreDestinationMode.Quarantine;

    /// <summary>The quarantine directory every run lands under unless told otherwise.</summary>
    public const string DefaultQuarantineDirectory = ".fbp-quarantine";

    /// <summary>The quarantine directory, relative to the chosen output.</summary>
    public string QuarantineDirectory { get; init; } = DefaultQuarantineDirectory;

    /// <summary>What to do about a file already at a destination.</summary>
    /// <remarks>
    /// Defaults to <see cref="ExistingDestinationPolicy.Preserve"/>: restore
    /// never destroys what it found.
    /// </remarks>
    public ExistingDestinationPolicy ExistingDestination { get; init; } = ExistingDestinationPolicy.Preserve;

    /// <summary>The displaced store every run moves a file aside into unless told otherwise.</summary>
    public const string DefaultDisplacedDirectory = ".fbp-displaced";

    /// <summary>
    /// The directory displaced files are moved into, relative to the restore
    /// root. Each run gets its own subdirectory, so two restores of the same
    /// path cannot overwrite one another's displaced copies.
    /// </summary>
    public string DisplacedDirectory { get; init; } = DefaultDisplacedDirectory;

    /// <summary>
    /// Distinguishes this run's displaced store from every other run's.
    /// </summary>
    /// <remarks>
    /// A single shared refuge with <c>overwrite: true</c> was worse than no
    /// refuge: restoring the same path twice destroyed the first displaced
    /// copy silently, which is precisely the data the policy exists to keep.
    /// </remarks>
    public required string RunId { get; init; }

    /// <summary>
    /// How many characters a run's id has, as <see cref="NewRunId"/> makes
    /// it: what a plan counts for the run's own quarantine folder before the
    /// run has an id (ADR-0170 Amendment 10).
    /// </summary>
    public const int RunIdLength = 16;

    /// <summary>A new run's id: eight random bytes in lower-case hex, <see cref="RunIdLength"/> characters.</summary>
    public static string NewRunId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(RunIdLength / 2));

    /// <summary>
    /// Whether this run resumes one cut short (FR-RST-008; ADR-0109): a file
    /// already at its destination holding the snapshot's content, its length
    /// and its whole-file hash both, is left as it stands, and its metadata
    /// applied again. Anything else lands as any run lands it.
    /// </summary>
    /// <remarks>
    /// Off by default: without being told, a run cannot know that a file
    /// like the snapshot's is its own rather than somebody's.
    /// </remarks>
    public bool Resume { get; init; }

    /// <summary>
    /// The earlier run whose quarantine folder this one lands in, when it
    /// resumes a quarantined run; null lands under its own. The displaced
    /// store stays this run's own, so nothing either run moved aside is in
    /// the other's way.
    /// </summary>
    public string? ResumedRunId { get; init; }

    /// <summary>
    /// Where the run assembles each file it writes, as a part named by the
    /// file's whole-file hash, and keeps one it was stopped in, or could not
    /// read all of, for a resume to take up (ADR-0129); null keeps none, and
    /// a file cut short is restored whole again.
    /// </summary>
    /// <remarks>
    /// A part is taken up only by a resume, as a file in place is: without
    /// being told, a run cannot know the part is its own.
    /// </remarks>
    public string? PartsDirectory { get; init; }

    /// <summary>
    /// How many small files' content is written at once (ADR-0230 §2): the
    /// processor count when null, never more than eight, and one restores a
    /// file at a time.
    /// </summary>
    public int? SmallFilesAtOnce { get; init; }

    /// <summary>The wall clock for receipt timestamps.</summary>
    public required ulong NowUnixMilliseconds { get; init; }
}

/// <summary>
/// Executes a restore plan: content first through the verifying engine
/// (per-segment content identifiers plus the whole-file hash before any
/// file reaches its destination), metadata strictly after content, and a
/// receipt that accounts for everything (FR-RST-004/005).
/// </summary>
public sealed class RestoreExecutor(
    RepositoryReader reader,
    RestoreTargetProfile target,
    ILogger? logger = null,
    Func<string, string, bool>? makeLink = null,
    IAlternateStreams? streams = null)
{
    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    /// <summary>
    /// How a further name is made for a file the run landed: the platform's
    /// call (<see cref="HardLinks.TryCreate"/>) unless the caller says how,
    /// as a test of a target that refuses one does.
    /// </summary>
    private readonly Func<string, string, bool> _makeLink = makeLink ?? HardLinks.TryCreate;

    /// <summary>
    /// What writes a file's alternate streams back where the target keeps
    /// them: the platform's calls unless the caller says what, as a case
    /// judged on a platform that keeps none does.
    /// </summary>
    private readonly IAlternateStreams _streams = streams ?? AlternateStreams.OfThisPlatform;

    /// <summary>
    /// What writes each item's captured metadata back, by the rule every
    /// way of restoring shares (ADR-0149), and remembers the names it has
    /// resolved, so a tree of one owner asks the system once.
    /// </summary>
    private readonly MetadataWriter _metadata = new(target.Metadata with { Streams = streams ?? AlternateStreams.OfThisPlatform });

    /// <summary>
    /// Whether this target translates a Linux ACL that names accounts by
    /// number by its folder's names (ADR-0234 §3), as the plan judged it.
    /// </summary>
    private readonly bool _translatesAcls = MetadataRules.TranslatesAcls(target.Metadata);

    /// <summary>
    /// The names each folder's chain gives the accounts its entries' ACLs
    /// name by number and their descriptors by SID, read as the plan read
    /// them: once a folder, at the first entry this run translates by them,
    /// and for no folder where it translates nothing (ADR-0234 §4).
    /// </summary>
    private readonly RestoreAccountNames _accountNames = new(async (tree, token) =>
        await reader.ReadSegmentAsync(tree, token).ConfigureAwait(false) is { Outcome: RecordReadOutcome.Ok, Plaintext: { } plaintext }
            ? plaintext
            : null);

    /// <summary>
    /// Whether this target keeps a file's streams as extended attributes of
    /// the same names, as Linux and macOS do (ADR-0179).
    /// </summary>
    private readonly bool _streamsAsAttributes = MetadataRules.KeepsStreamsAsAttributes(
        EntryKind.File, target.SupportsAlternateStreams, target.SupportsExtendedAttributes && ExtendedAttributes.CanSet);

    /// <summary>
    /// Reads ahead of the restore loop so a blob costs one GET rather than
    /// one a file (NFR-PERF-009). A wave prefetches the manifests of a
    /// bounded run of upcoming items, reads them, and prefetches every
    /// segment they name — so the reader is asked for everything one blob
    /// owes this stretch of the restore before it is asked for any of it,
    /// and can coalesce accordingly.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Bounded twice, because a plan is not: by items, so a wave never holds
    /// more manifests than a machine should; and by the bytes the reader
    /// reports fetching, at half its own budget, so the wave's own runs are
    /// never evicted by its own later ones before the loop consumes them.
    /// </para>
    /// <para>
    /// The next wave is filled on the thread pool while the loop works
    /// through the one before (ADR-0231), so at most two are held: the one
    /// the loop is in and the next. Each is filled in plan order, and the
    /// loop takes the next only once it is filled, so it reads what it would
    /// have read one wave at a time. A wave the run never reaches is stopped
    /// and waited for before the run ends, so nothing it started reads once
    /// the run has returned.
    /// </para>
    /// <para>
    /// Each manifest is read once. The wave keeps the record it read and the
    /// loop takes it, so looking ahead costs a decode rather than a second
    /// decrypt — and a read the wave could not make is simply not cached,
    /// leaving the loop to make it and to report what it finds, which is
    /// where the receipt's account of a failure belongs. A folder's manifest
    /// is its tree, read for the folder's own metadata (ADR-0086); it sits in
    /// the metadata blobs beside the files' and names no segments.
    /// </para>
    /// <para>
    /// A file a resumed run will leave as it stands needs none of its
    /// content, so the wave asks <c>landed</c> where it stands and prefetches
    /// none of it when it stands somewhere.
    /// </para>
    /// <para>
    /// A file's alternate streams are read with its segments where the target
    /// writes them back (<paramref name="streams"/>), and not at all where it
    /// does not.
    /// </para>
    /// </remarks>
    private sealed class PrefetchWave(
        RepositoryReader reader,
        RestorePlan plan,
        Func<int, FileVersionManifest, CancellationToken, ValueTask<string?>> landed,
        Func<FileVersionManifest, bool> takesUpAPart,
        bool streams) : IAsyncDisposable
    {
        private const int MaximumItems = 1024;
        private const int MaximumSegments = 512;

        private Wave _wave = new(0, []);
        private Task<Wave>? _next;
        private CancellationTokenSource? _stopping;

        /// <summary>
        /// The manifest record for <paramref name="objectId"/>, from the wave
        /// when it has it and from the reader when it does not.
        /// </summary>
        public async ValueTask<RecordReadResult> ReadManifestAsync(
            int index, ObjectId objectId, CancellationToken cancellationToken)
        {
            // Nothing to coalesce without a location source, so nothing to
            // read ahead for: the footer path reads each manifest at its own
            // turn, exactly as it did.
            if (reader.ReadsFromLocations && index >= _wave.Through)
            {
                await TakeAsync(index, cancellationToken).ConfigureAwait(false);
            }

            if (_wave.Read.Remove(objectId, out var cached))
            {
                return cached;
            }

            return await reader.ReadSegmentAsync(objectId, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Stops the next wave, if one is being filled, and waits for it.</summary>
        public async ValueTask DisposeAsync()
        {
            if (_next is { } next)
            {
                _next = null;
                await _stopping!.CancelAsync().ConfigureAwait(false);

                // A wave the run never reached has nothing to say, whatever
                // stopped it; what it threw is observed here and dropped.
                await ((Task)next).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                _ = next.Exception;
            }

            _stopping?.Dispose();
            _stopping = null;
        }

        /// <summary>
        /// Takes the wave that starts at or before <paramref name="index"/>
        /// and covers it, the one filled ahead when it does, and starts
        /// filling the one after it.
        /// </summary>
        private async ValueTask TakeAsync(int index, CancellationToken cancellationToken)
        {
            var next = _next;
            _next = null;

            // What filling it ahead threw is thrown here, where filling it
            // now would have thrown it. A wave the loop has passed, because
            // the items it covers were refused before their manifests were
            // read, is filled again from where the loop is.
            var wave = next is null ? null : await next.ConfigureAwait(false);
            if (wave is null || index >= wave.Through)
            {
                wave = await FillAsync(index, cancellationToken).ConfigureAwait(false);
            }

            _wave = wave;
            if (wave.Through < plan.Items.Count)
            {
                _stopping ??= CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var from = wave.Through;
                var stopping = _stopping.Token;
                _next = Task.Run(() => FillAsync(from, stopping), stopping);
            }
        }

        private async Task<Wave> FillAsync(int from, CancellationToken cancellationToken)
        {
            var read = new Dictionary<ObjectId, RecordReadResult>();
            var last = Math.Min(plan.Items.Count, from + MaximumItems);
            var manifests = plan.Items
                .Take(last)
                .Skip(from)
                .Select(item => item.ObjectId)
                .ToList();

            var through = from + 1;
            if (manifests.Count == 0)
            {
                return new Wave(last, read);
            }

            try
            {
                await reader.PrefetchAsync(manifests, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException)
            {
                // A prefetch is never the thing that fails a restore: the
                // loop reads what it needs and reports what it finds.
                return new Wave(through, read);
            }

            // Asked for together, not file by file: a blob holds the segments
            // of several consecutive files, and one prefetch a file would
            // fetch its own stretch of that blob each time.
            var ceiling = reader.Prefetch.BudgetBytes / 2;
            var pending = new List<ObjectId>();
            var held = 0L;

            for (var index = from; index < last && held < ceiling; index++)
            {
                var item = plan.Items[index];
                RecordReadResult result;
                try
                {
                    result = await reader.ReadSegmentAsync(item.ObjectId, cancellationToken).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    break;
                }

                read[item.ObjectId] = result;
                through = index + 1;

                if (item.Kind == EntryKind.DirectoryPlaceholder || result.Outcome != RecordReadOutcome.Ok)
                {
                    continue;
                }

                FileVersionManifest manifest;
                try
                {
                    manifest = FileVersionManifestCodec.Decode(result.Plaintext!);
                }
                catch (Exception decode) when (decode is FormatException or ManifestValidationException)
                {
                    // The loop decodes the same bytes and answers for it.
                    continue;
                }

                // A file a part holds some of is read for what it lacks once
                // the part is taken up, and not ahead of it.
                if (await landed(index, manifest, cancellationToken).ConfigureAwait(false) is not null
                    || takesUpAPart(manifest))
                {
                    continue;
                }

                pending.AddRange(streams
                    ? manifest.ContentObjects()
                    : manifest.SegmentReferences.Select(reference => reference.ObjectId));

                // Flushed by count, because the bytes are only known once
                // they are fetched and a wave must not ask for more than the
                // reader can hold. At the segment size the product targets
                // this is about half its budget.
                if (pending.Count >= MaximumSegments)
                {
                    held += await FlushAsync(pending, cancellationToken).ConfigureAwait(false);
                }
            }

            await FlushAsync(pending, cancellationToken).ConfigureAwait(false);
            return new Wave(through, read);
        }

        private async ValueTask<long> FlushAsync(List<ObjectId> pending, CancellationToken cancellationToken)
        {
            if (pending.Count == 0)
            {
                return 0;
            }

            try
            {
                return await reader.PrefetchAsync(pending, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException)
            {
                // A prefetch is never the thing that fails a restore.
                return 0;
            }
            finally
            {
                pending.Clear();
            }
        }

        /// <summary>
        /// The manifest records read for one wave, by object, and the plan
        /// index it covers up to: every item before it either has its record
        /// here or is read by the loop itself.
        /// </summary>
        private sealed record Wave(int Through, Dictionary<ObjectId, RecordReadResult> Read);
    }

    /// <summary>Runs <paramref name="plan"/> into <paramref name="outputDirectory"/>.</summary>
    public async ValueTask<RestoreReceipt> ExecuteAsync(
        RestorePlan plan,
        string outputDirectory,
        RestoreExecutionOptions options,
        CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(plan);
        ThrowHelper.ThrowIfNullOrWhiteSpace(outputDirectory);
        ThrowHelper.ThrowIfNull(options);

        using var activity = FallbackPlan.Domain.Diagnostics.EngineDiagnostics.Activities.StartActivity("restore");

        // A run whose own folder cannot be made writes nothing, and says why
        // of each item rather than ending without a receipt (ADR-0180
        // Amendment 7).
        if (Refusal(() => Directory.CreateDirectory(outputDirectory)) is { } outputRefused)
        {
            return Refused(plan, Path.GetFullPath(outputDirectory), options, NothingWritten(outputRefused));
        }

        // Resolved once, and every destination is checked against it. A
        // repository is not a trusted source of path text: the threat model
        // treats other participants and historical data as adversarial, so a
        // manifest naming "../../.ssh/authorized_keys" must be refused by
        // construction rather than by whoever wrote the store.
        var chosen = new DirectoryInfo(outputDirectory).FullName;

        // Quarantine by default (08 §3.1): restored historical content lands
        // under a directory of its own rather than directly where the operator
        // pointed, unless they said in place. Displaced files stay beside the
        // chosen output, not inside the quarantine — they are the user's
        // current files and were never in question. A resumed quarantined
        // run lands in the folder of the run it continues (ADR-0109).
        var quarantineRun = options.ResumedRunId ?? options.RunId;
        var root = options.DestinationMode == RestoreDestinationMode.Quarantine
            ? Path.Combine(chosen, options.QuarantineDirectory, quarantineRun)
            : chosen;

        // The quarantine folder's name is fixed, so an earlier run in place
        // into this output can have restored a repository's link there. Taken
        // as a root, it would be followed through that link as a root the
        // person chose is (ADR-0159); resolved under the output's own root as
        // a restored path is, a link leading out refuses the run before
        // anything is written (ADR-0152 Amendment 3).
        if (options.DestinationMode == RestoreDestinationMode.Quarantine
            && !TryResolve(chosen, $"{options.QuarantineDirectory}/{quarantineRun}", out _, out var quarantineRefusal))
        {
            return Refused(
                plan, root, options,
                Strings.FormatRestoreExecutor_QuarantineRefused(quarantineRefusal, $"{options.QuarantineDirectory}/{quarantineRun}"));
        }

        if (Refusal(() => Directory.CreateDirectory(root)) is { } rootRefused)
        {
            return Refused(plan, root, options, NothingWritten(rootRefused));
        }

        var engine = new RestoreEngine(reader);
        var spools = RestorePlanner.SpoolsOf(plan.Items);
        var items = new List<ReceiptItem>();
        var folders = new List<Folder>();
        var displaced = new List<string>();

        // Where each folder the plan makes lands, which a link made before
        // it may name: Windows makes a folder's link apart from a file's
        // (ADR-0181).
        var folderDestinations = new Lazy<HashSet<string>>(() => new HashSet<string>(
            plan.Items
                .Where(item => item.Kind == EntryKind.DirectoryPlaceholder)
                .Select(item => TryResolve(root, item.Path, out var folder, out _) ? Path.GetFullPath(folder) : null)
                .OfType<string>(),
            target.CaseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase));

        // The first name of each hard-link group the run lands, by group, so
        // a later name can be made that file again (ADR-0102).
        var groups = new Dictionary<string, LandedName>(StringComparer.Ordinal);

        // Each file and link the run landed with flags, in the order it
        // landed them, for the pass that sets them once nothing more lands.
        var flagged = new List<Flagged>();

        var existingPolicy = options.ExistingDestination.ToString();
        Log.RestoreStarting(_logger, plan.Items.Count, new LogPath(root), new LogLabel(existingPolicy));

        // Reads ahead of the loop so that a blob is fetched once rather than
        // once a file (NFR-PERF-009). Prefetching only the file being
        // restored is not enough: consecutive files share the blob they were
        // written into, so each would fetch the stretch after the last one's
        // — one read per (file, blob) pair, which is one read a file and not
        // one a blob. The wave prefetches a bounded run of upcoming items'
        // manifests and their segments together, so everything one blob owes
        // this restore is asked for at once.
        // Written by the wave filled ahead and read by the loop at once
        // (ADR-0231).
        var landedAt = new ConcurrentDictionary<int, string?>();
        var listed = new ConcurrentDictionary<string, string[]>(StringComparer.Ordinal);
        if (options.PartsDirectory is { } parts)
        {
            Directory.CreateDirectory(parts);
        }

        var wave = new PrefetchWave(reader, plan, LandedAsync, TakesUpAPart, target.SupportsAlternateStreams || _streamsAsAttributes);
        await using var stopsTheWaveAhead = wave.ConfigureAwait(false);

        bool TakesUpAPart(FileVersionManifest manifest) =>
            options.Resume && PartOf(manifest) is { } part && File.Exists(part);

        string? PartOf(FileVersionManifest manifest) => options.PartsDirectory is { } directory
            ? Path.Combine(directory, RestorePart.NameOf(manifest))
            : null;

        // Where a resumed run finds a FIFO it made earlier: at its name, or,
        // under rename with something else in the way, beside it under a name
        // the restore writes. A FIFO holds nothing to compare, so one standing
        // there is what the run would make (ADR-0026 §4, amended 2026-12).
        string? LandedFifo(string destination)
        {
            if (SpecialFiles.IsFifoAt(destination))
            {
                return destination;
            }

            return options.ExistingDestination == ExistingDestinationPolicy.WriteBeside && File.Exists(destination)
                ? BesideCopies(destination, target, listed).FirstOrDefault(SpecialFiles.IsFifoAt)
                : null;
        }

        static bool IsOneSegment(FileVersionManifest manifest) =>
            manifest.SegmentReferences.Count <= 1 && manifest.ReferenceRuns.Count == 0;

        // Where a resumed run finds each file already landed, decided once:
        // ahead of the loop, so none of its content is read, and in it. That
        // is where this run would land it: its destination, or, under rename
        // with a file in the way, beside it (ADR-0109 Amendment 1). Ahead of
        // the loop means before the files ahead of it in the plan have all
        // landed, as it always meant for those in its own wave (ADR-0231).
        async ValueTask<string?> LandedAsync(int at, FileVersionManifest manifest, CancellationToken token)
        {
            if (!options.Resume || manifest.EntryKind != EntryKind.File)
            {
                return null;
            }

            if (landedAt.TryGetValue(at, out var known))
            {
                return known;
            }

            string? found = null;
            if (TryResolve(root, plan.Items[at].Path, out var where, out _))
            {
                if (await HoldsAsync(where, manifest, token).ConfigureAwait(false))
                {
                    found = where;
                }
                else if (options.ExistingDestination == ExistingDestinationPolicy.WriteBeside && File.Exists(where))
                {
                    foreach (var copy in BesideCopies(where, target, listed))
                    {
                        if (await HoldsAsync(copy, manifest, token).ConfigureAwait(false))
                        {
                            found = copy;
                            break;
                        }
                    }
                }
            }

            landedAt[at] = found;
            return found;
        }

        // A file's content written into its spool, and what that came to:
        // the engine's result, or the fault that stopped it, which fails the
        // file alone; null where the run was stopped in it.
        async ValueTask<Assembled?> AssembleAsync(FileVersionManifest manifest, string spool, CancellationToken token)
        {
            try
            {
                // Whatever stands at the spool's name, a link a repository
                // restored there included, is removed rather than opened, and
                // the spool is made new, as the recovery tool's is (ADR-0152
                // Amendment 1): opening the name would follow the link, taking
                // the file's content wherever it leads.
                File.Delete(spool);
                if (IsOneSegment(manifest) && !TakesUpAPart(manifest))
                {
                    // Nothing within a file of one segment can be resumed
                    // from, so no part is made of it: it is assembled in its
                    // spool, written once, and the engine removes it there if
                    // it does not verify (ADR-0129 Amendment 1).
                    return new Assembled(await engine.AssembleFileAsync(manifest, spool, token).ConfigureAwait(false), null);
                }

                var output = new FileStream(spool, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                await using (output.ConfigureAwait(false))
                {
                    return new Assembled(
                        PartOf(manifest) is { } part
                            ? await engine.RestoreFileAsync(manifest, output, part, options.Resume, token).ConfigureAwait(false)
                            : await engine.RestoreFileAsync(manifest, output, token).ConfigureAwait(false),
                        null);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Same containment as the manifest read: the fault fails this
                // item, the spool never becomes the destination, and the run
                // carries on. A folder at the spool's name is refused as
                // unauthorised, not as an I/O fault.
                return new Assembled(null, exception.Message);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                _ = LeftBehind(spool);
                return null;
            }
        }

        // What the run records of a file whose content was written: the
        // checks at its destination, the policy, the move into place, its
        // streams and metadata, its hard-link group's first name, its flags
        // and its receipt item, in that order.
        async ValueTask RecordFileAsync(
            RestorePlanItem item,
            FileVersionManifest manifest,
            string destination,
            string spool,
            Assembled assembled,
            string? group,
            string? notLinked,
            CancellationToken token)
        {
            if (assembled.Fault is { } fault)
            {
                items.Add(new ReceiptItem
                {
                    Path = item.Path, Outcome = "failed", Bytes = 0, Detail = Joined(fault, LeftBehind(spool)),
                });
                return;
            }

            var result = assembled.Result!;
            if (!result.Success)
            {
                items.Add(new ReceiptItem
                {
                    Path = item.Path, Outcome = "failed", Bytes = 0, Detail = Joined(result.FailureDetail, LeftBehind(spool)),
                });
                return;
            }

            // A directory at the destination is no policy's to
            // resolve: Preserve would displace a subtree it never
            // planned, Replace would delete one. File.Exists is false
            // for a directory, so without this check the policies are
            // silently skipped and the final move throws — aborting
            // the run instead of failing the item.
            if (Directory.Exists(destination))
            {
                items.Add(new ReceiptItem
                {
                    Path = item.Path, Outcome = "failed", Bytes = 0,
                    Detail = Joined(Strings.RestoreExecutor_DirectoryInTheWay, LeftBehind(spool)),
                });
                return;
            }

            var landing = destination;
            string? writtenAs = null;
            if (File.Exists(destination))
            {
                if (options.ExistingDestination == ExistingDestinationPolicy.Fail)
                {
                    items.Add(new ReceiptItem
                    {
                        Path = item.Path, Outcome = "failed", Bytes = 0,
                        Detail = Joined(Strings.RestoreExecutor_FileInTheWay, LeftBehind(spool)),
                    });
                    return;
                }

                if (options.ExistingDestination == ExistingDestinationPolicy.Preserve)
                {
                    // Moved aside before the verified version lands, into
                    // this run's own store. overwrite is false on purpose:
                    // if something is already there the displaced copy is
                    // not ours to destroy.
                    if (!TryDisplace(chosen, item.Path, options, out var refuge, out var displacedRefusal))
                    {
                        items.Add(new ReceiptItem
                        {
                            Path = item.Path, Outcome = "failed", Bytes = 0, Detail = Joined(displacedRefusal, LeftBehind(spool)),
                        });
                        return;
                    }

                    // A flag on the file, or on its folder, refuses
                    // the move, which fails this item alone (ADR-0180
                    // Amendment 7).
                    if (MoveAside(destination, refuge) is { } notMoved)
                    {
                        items.Add(new ReceiptItem
                        {
                            Path = item.Path, Outcome = "failed", Bytes = 0,
                            Detail = Joined(NotMovedAside(notMoved), LeftBehind(spool)),
                        });
                        return;
                    }

                    displaced.Add(item.Path);
                    Log.DisplacedExisting(_logger, new LogPath(destination), new LogPath(refuge));
                }

                if (options.ExistingDestination == ExistingDestinationPolicy.WriteBeside)
                {
                    // The live file is kept and the restored copy lands
                    // beside it under a dated name (ADR-0041). Built as
                    // the resolved destination's directory plus a new
                    // final component, so containment holds by
                    // construction.
                    if (!TryBesideName(destination, options.NowUnixMilliseconds, target, out landing, out var besideRefusal))
                    {
                        items.Add(new ReceiptItem
                        {
                            Path = item.Path, Outcome = "failed", Bytes = 0, Detail = Joined(besideRefusal, LeftBehind(spool)),
                        });
                        return;
                    }

                    writtenAs = BesidePath(item.Path, landing);
                    Log.WroteBeside(_logger, new LogPath(destination), new LogPath(landing));
                }
            }

            try
            {
                RestorePaths.MoveOver(spool, landing);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The landing itself can fault — something raced into
                // the checked path, or the platform refused the write.
                // Contained like every other per-item fault.
                items.Add(new ReceiptItem
                {
                    Path = item.Path, Outcome = "failed", Bytes = 0, Detail = Joined(exception.Message, LeftBehind(spool)),
                });
                return;
            }

            var streamsLeft = await WriteStreamsAsync(landing, manifest, token).ConfigureAwait(false);
            var runsReadAround = await RunSegmentsReadAroundAsync(manifest, token).ConfigureAwait(false);
            var names = await NamesForAsync(item, manifest.Metadata, token).ConfigureAwait(false);
            var (settled, notApplied, degraded) = Settle(
                item, manifest, landing, (ulong)result.Length, writtenAs, notLinked, foundInPlace: false,
                streamsLeft, names, resumedAt: (ulong)result.Resumed, readAroundInRuns: runsReadAround);
            if (!degraded && group is not null && notLinked is null)
            {
                groups.TryAdd(group, new LandedName(HardLinkGroups.KeyOf(manifest)!, item.Path, landing, notApplied));
            }

            Flag(flagged, items.Count, item.Path, writtenAs, landing, WantedFlags(manifest), EntryKind.File);
            items.Add(settled);
        }

        // Each name the run has landed, taken up as the next item begins, so
        // a volume that takes two of the snapshot's names for one is met
        // with what landed there named (ADR-0170 Amendment 3).
        var landedNames = new NamesLanded();
        var noted = 0;
        void NoteLanded()
        {
            for (; noted < items.Count; noted++)
            {
                if (items[noted] is { Outcome: "restored" or "degraded", WrittenAs: null } landed)
                {
                    landedNames.Add(landed.Path);
                }
            }
        }

        // Small files whose content is being written, oldest first. Each is
        // recorded once every item before it in the plan has been, whichever
        // finishes first, so the receipt and everything that depends on
        // order are what one file at a time gives (ADR-0230 §3). A fault the
        // run does not contain leaves none of them writing, and none of
        // their spools behind.
        var window = Math.Clamp(options.SmallFilesAtOnce ?? Environment.ProcessorCount, 1, MostSmallFilesAtOnce);
        var inFlight = new FilesInFlight();
        await using var abandonsWhatIsInFlight = inFlight.ConfigureAwait(false);

        // Records the files in flight, oldest first, until no more than keep
        // remain. A file the run was stopped in is not recorded, nor is any
        // after it, and their spools go, so a stopped run's receipt is a
        // whole prefix of the plan (ADR-0230 §5). Each is let finish or fail
        // first: its spool is made before its content is read, and goes on
        // being written until it is. Answers whether the run was stopped.
        async ValueTask<bool> RecordInFlightAsync(int keep)
        {
            var stopped = false;
            while (inFlight.Count > keep && inFlight.TryTake(out var next))
            {
                if (stopped)
                {
                    await ((Task)next.Content).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    _ = LeftBehind(next.Spool);
                    continue;
                }

                if (await next.Content.ConfigureAwait(false) is not { } written)
                {
                    stopped = true;
                    keep = 0;
                    continue;
                }

                await RecordFileAsync(
                        next.Item, next.Manifest, next.Destination, next.Spool, written, group: null, notLinked: null,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            NoteLanded();
            return stopped;
        }

        // An item refused before any content of its own is written is
        // recorded in its turn, after the files in flight before it. Answers
        // whether the run was stopped in one of those, in which case the
        // refusal is not recorded either.
        async ValueTask<bool> RefusedAsync(ReceiptItem refused)
        {
            if (await RecordInFlightAsync(keep: 0).ConfigureAwait(false))
            {
                return true;
            }

            items.Add(refused);
            return false;
        }

        for (var index = 0; index < plan.Items.Count; index++)
        {
            var item = plan.Items[index];

            // Only a file the plan says is small may be in flight; anything
            // else is restored alone, once those before it are recorded.
            var mayFly = window > 1 && item.Kind == EntryKind.File && item.Length <= SmallFileBound;
            if (!mayFly && inFlight.Count > 0 && await RecordInFlightAsync(keep: 0).ConfigureAwait(false))
            {
                break;
            }

            NoteLanded();

            // Cooperative stop, not an exception: break so the receipt is still
            // produced and Aggregate can see fewer items than planned and
            // report Cancelled (architecture 08 §3's outcome, previously
            // unreachable because this threw before the receipt was built).
            // Stopping between items means every item already in the receipt is
            // whole — a cancelled restore leaves the same class of state a
            // completed prefix would.
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            // The name a file is first written under is the run's own
            // (ADR-0173): an entry there, or below it, would be removed when
            // that file spools, after the receipt had counted it restored
            // (ADR-0152 Amendment 4).
            if (RestorePlanner.SpooledThere(item.Path, spools) is { } spooled)
            {
                if (await RefusedAsync(new ReceiptItem
                {
                    Path = item.Path, Outcome = "failed", Bytes = 0,
                    Detail = Strings.FormatRestoreExecutor_SpooledHere(spooled),
                }).ConfigureAwait(false))
                {
                    break;
                }

                continue;
            }

            if (!TryResolve(root, item.Path, out var destination, out var refusal))
            {
                if (await RefusedAsync(new ReceiptItem
                {
                    Path = item.Path, Outcome = "failed", Bytes = 0, Detail = refusal,
                }).ConfigureAwait(false))
                {
                    break;
                }

                continue;
            }

            // No two files in flight write one name or one spool, under any
            // folding a target may apply (ADR-0230 §1): the later waits for
            // the earlier to be recorded, and then meets it as landed.
            var spool = RestorePaths.SpoolBeside(destination, "restore");
            if (inFlight.Writes(destination, spool) && await RecordInFlightAsync(keep: 0).ConfigureAwait(false))
            {
                break;
            }

            if (item.Kind == EntryKind.DirectoryPlaceholder)
            {
                // Read before the folder is made, so a run stopped mid-read
                // leaves nothing the receipt does not account for.
                EntryMetadata? captured;
                string? unread;
                try
                {
                    (captured, unread) = OwnMetadata(
                        await wave.ReadManifestAsync(index, item.ObjectId, cancellationToken).ConfigureAwait(false));
                }
                catch (IOException exception)
                {
                    (captured, unread) = (null, exception.Message);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                // Whatever already stands here keeps its own metadata: no
                // existing-file policy reaches a folder (ADR-0086).
                var found = Directory.Exists(destination);
                if (Refusal(() => Directory.CreateDirectory(destination)) is { } folderRefused)
                {
                    items.Add(new ReceiptItem { Path = item.Path, Outcome = "failed", Bytes = 0, Detail = folderRefused });
                    continue;
                }

                items.Add(new ReceiptItem { Path = item.Path, Outcome = "restored", Bytes = 0 });
                folders.Add(new Folder(
                    items.Count - 1, item, destination, found,
                    captured is null ? CapturedMetadata.None : MetadataRules.Captured(captured),
                    captured is null ? null : captured with
                    {
                        WindowsSecurityDescriptor = target.SupportsSecurityDescriptors ? captured.WindowsSecurityDescriptor : null,
                        AlternateStreams = [],
                    },
                    unread,
                    captured is null ? null : await NamesForAsync(item, captured, cancellationToken).ConfigureAwait(false)));
                continue;
            }

            RecordReadResult read;
            try
            {
                read = await wave.ReadManifestAsync(index, item.ObjectId, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException exception)
            {
                // A store fault is contained to the item it hit (architecture
                // 08 §3): the receipt accounts for it as failed and the run
                // continues, exactly as an unreadable record does. Letting it
                // propagate aborted the whole run with no receipt at all.
                if (await RefusedAsync(new ReceiptItem
                {
                    Path = item.Path, Outcome = "failed", Bytes = 0, Detail = exception.Message,
                }).ConfigureAwait(false))
                {
                    break;
                }

                continue;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The token fired inside this item's read rather than between
                // items. The posture is the same as the between-items check
                // above: stop, and still produce the receipt — a cancelled
                // restore that throws instead loses the account of what DID
                // land, which is the receipt's whole reason to exist.
                break;
            }

            if (read.Outcome != RecordReadOutcome.Ok)
            {
                if (await RefusedAsync(new ReceiptItem
                {
                    Path = item.Path, Outcome = "failed", Bytes = 0,
                    Detail = Strings.FormatRestoreExecutor_ManifestRead(read.Outcome),
                }).ConfigureAwait(false))
                {
                    break;
                }

                continue;
            }

            var manifest = FileVersionManifestCodec.Decode(read.Plaintext!);
            if (Refusal(() => Directory.CreateDirectory(Path.GetDirectoryName(destination)!)) is { } parentRefused)
            {
                if (await RefusedAsync(new ReceiptItem { Path = item.Path, Outcome = "failed", Bytes = 0, Detail = parentRefused }).ConfigureAwait(false))
                {
                    break;
                }

                continue;
            }

            // A volume that takes two of the snapshot's names for one finds
            // the first standing where the second lands. That is the run's
            // own file, restored and counted, and no policy for somebody
            // else's file is to move it, replace it or fail over it unnamed
            // (ADR-0170 Amendment 3). Under rename the second lands beside
            // it, as beside anyone's. A FIFO the target makes lands as a file
            // does.
            var fifo = manifest.EntryKind == EntryKind.Special && target.MakesFifos && SpecialFiles.IsFifo(manifest.CaptureDiagnostics);
            if (options.ExistingDestination != ExistingDestinationPolicy.WriteBeside
                && (manifest.EntryKind is EntryKind.File or EntryKind.Symlink || fifo)
                && landedNames.TakenForOneAt(item.Path, destination) is { } takenFor)
            {
                if (await RefusedAsync(new ReceiptItem
                {
                    Path = item.Path, Outcome = "failed", Bytes = 0,
                    Detail = Strings.FormatRestoreExecutor_TakenForOne(takenFor),
                }).ConfigureAwait(false))
                {
                    break;
                }

                continue;
            }

            if (manifest.EntryKind != EntryKind.File && await RecordInFlightAsync(keep: 0).ConfigureAwait(false))
            {
                break;
            }

            switch (manifest.EntryKind)
            {
                case EntryKind.File:
                {
                    // A later name of a group the run has landed is a link to
                    // that file, where it agrees with it and the target makes
                    // one; otherwise it is restored as a file of its own, and
                    // says why. Its first name is recorded before either.
                    var group = HardLinkGroups.GroupOf(manifest);
                    if (group is not null && await RecordInFlightAsync(keep: 0).ConfigureAwait(false))
                    {
                        break;
                    }

                    string? notLinked = null;
                    if (group is not null && groups.TryGetValue(group, out var first))
                    {
                        if (!string.Equals(first.Key, HardLinkGroups.KeyOf(manifest), StringComparison.Ordinal))
                        {
                            notLinked = Strings.FormatRestoreExecutor_NotLinkedDiffers(first.Path);
                        }
                        else if (Link(item, destination, first, chosen, displaced, options) is { } linked)
                        {
                            if (linked.LinkedTo is not null)
                            {
                                Flag(flagged, items.Count, item.Path, linked.WrittenAs, first.Landing, WantedFlags(manifest), EntryKind.File, shares: first.Landing);
                            }

                            items.Add(linked);
                            continue;
                        }
                        else
                        {
                            notLinked = Strings.FormatRestoreExecutor_NotLinkedRefused(first.Path);
                        }
                    }

                    // A resumed run leaves what an earlier one landed as it
                    // stands, whatever the policy says: the policy is about
                    // somebody else's file, and this one holds exactly what
                    // the run would write (ADR-0109).
                    string? inPlace;
                    try
                    {
                        inPlace = await LandedAsync(index, manifest, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        break;
                    }

                    if (inPlace is { } standing)
                    {
                        if (await RecordInFlightAsync(keep: 0).ConfigureAwait(false))
                        {
                            break;
                        }

                        var keptStreams = await WriteStreamsAsync(standing, manifest, cancellationToken).ConfigureAwait(false);
                        var keptNames = await NamesForAsync(item, manifest.Metadata, cancellationToken).ConfigureAwait(false);
                        var (kept, keptNotApplied, keptDegraded) = Settle(
                            item, manifest, standing, manifest.LogicalLength,
                            writtenAs: string.Equals(standing, destination, StringComparison.Ordinal) ? null : BesidePath(item.Path, standing),
                            notLinked, foundInPlace: true, keptStreams, keptNames);
                        if (!keptDegraded && group is not null && notLinked is null)
                        {
                            groups.TryAdd(group, new LandedName(HardLinkGroups.KeyOf(manifest)!, item.Path, standing, keptNotApplied));
                        }

                        Flag(flagged, items.Count, item.Path, kept.WrittenAs, standing, WantedFlags(manifest), EntryKind.File);
                        items.Add(kept);
                        break;
                    }

                    if (mayFly && group is null && IsOneSegment(manifest) && manifest.LogicalLength <= SmallFileBound
                        && !TakesUpAPart(manifest))
                    {
                        // Its content is written beside the files around
                        // it; it is recorded in its turn (ADR-0230 §1, §3).
                        if (await RecordInFlightAsync(keep: window - 1).ConfigureAwait(false))
                        {
                            break;
                        }

                        inFlight.Add(new InFlight(
                            item, manifest, destination, spool,
                            Task.Run(() => AssembleAsync(manifest, spool, cancellationToken).AsTask(), CancellationToken.None)));
                        break;
                    }

                    if (await RecordInFlightAsync(keep: 0).ConfigureAwait(false))
                    {
                        break;
                    }

                    if (await AssembleAsync(manifest, spool, cancellationToken).ConfigureAwait(false) is not { } assembled)
                    {
                        // Stopped in the file: the spool never becomes the
                        // destination and the receipt still accounts for what
                        // landed. The break leaves the switch; the check at
                        // the top of the loop ends the run.
                        break;
                    }

                    await RecordFileAsync(item, manifest, destination, spool, assembled, group, notLinked, cancellationToken)
                        .ConfigureAwait(false);
                    break;
                }

                case EntryKind.Symlink when manifest.LinkTarget is { } linkTarget
                    && (target.SupportsSymlinks || MadeAJunction(manifest, linkTarget, target)):
                {
                    // The existing-destination policy applies here exactly as
                    // it does to files — this case once deleted whatever stood
                    // at the destination unconditionally, which made Preserve
                    // a policy the run only mostly followed.
                    var targetText = System.Text.Encoding.UTF8.GetString(linkTarget.Span);
                    var junction = MountPoints.IsJunction(manifest.LinkForm, manifest.CaptureDiagnostics, targetText);
                    var linkLanding = destination;
                    string? linkWrittenAs = null;
                    try
                    {
                        if (File.Exists(destination) || Directory.Exists(destination))
                        {
                            switch (options.ExistingDestination)
                            {
                                case ExistingDestinationPolicy.Fail:
                                    items.Add(new ReceiptItem
                                    {
                                        Path = item.Path, Outcome = "failed", Bytes = 0,
                                        Detail = Strings.RestoreExecutor_SomethingInTheWay,
                                    });
                                    continue;

                                case ExistingDestinationPolicy.Preserve:
                                    if (!TryDisplace(chosen, item.Path, options, out var linkRefuge, out var linkRefusal))
                                    {
                                        items.Add(new ReceiptItem
                                        {
                                            Path = item.Path, Outcome = "failed", Bytes = 0, Detail = linkRefusal,
                                        });
                                        continue;
                                    }

                                    if (MoveAside(destination, linkRefuge) is { } linkNotMoved)
                                    {
                                        items.Add(new ReceiptItem
                                        {
                                            Path = item.Path, Outcome = "failed", Bytes = 0, Detail = NotMovedAside(linkNotMoved),
                                        });
                                        continue;
                                    }

                                    displaced.Add(item.Path);
                                    break;

                                case ExistingDestinationPolicy.WriteBeside:
                                    if (!TryBesideName(destination, options.NowUnixMilliseconds, target, out linkLanding, out var linkBesideRefusal))
                                    {
                                        items.Add(new ReceiptItem
                                        {
                                            Path = item.Path, Outcome = "failed", Bytes = 0, Detail = linkBesideRefusal,
                                        });
                                        continue;
                                    }

                                    linkWrittenAs = BesidePath(item.Path, linkLanding);
                                    break;

                                default: // Replace
                                    File.Delete(destination);
                                    break;
                            }
                        }

                        if (junction && target.MakesJunctions)
                        {
                            if (target.Junctions.Make(linkLanding, targetText) is { } refused)
                            {
                                items.Add(new ReceiptItem
                                {
                                    Path = item.Path, Outcome = "failed", Bytes = 0, Detail = refused,
                                });
                                continue;
                            }
                        }
                        else
                        {
                            // Windows resolves only its own separators in a link,
                            // and makes a folder's link apart from a file's.
                            var made = OperatingSystem.IsWindows() ? SymbolicLinks.TargetOnWindows(targetText) : targetText;
                            SymbolicLinks.Create(
                                linkLanding,
                                made,
                                OperatingSystem.IsWindows() && SymbolicLinks.PointsAtAFolder(
                                    manifest.Metadata.FileAttributes,
                                    () => SymbolicLinks.PathNamed(linkLanding, made) is var named
                                        && (folderDestinations.Value.Contains(named) || Directory.Exists(named))));
                        }
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        // A directory (or an undeletable entry) at a link's
                        // destination is contained to this item, like every
                        // other write fault.
                        items.Add(new ReceiptItem
                        {
                            Path = item.Path, Outcome = "failed", Bytes = 0, Detail = exception.Message,
                        });
                        continue;
                    }

                    // Onto the link the run just made, never through it.
                    var linkWritten = _metadata.Write(
                        linkLanding, manifest.Metadata, EntryKind.Symlink,
                        await NamesForAsync(item, manifest.Metadata, cancellationToken).ConfigureAwait(false));
                    Flag(flagged, items.Count, item.Path, linkWrittenAs, linkLanding, WantedFlags(manifest), EntryKind.Symlink);
                    items.Add(ReadAroundOf(item.ObjectId, manifest, new ReceiptItem
                    {
                        Path = item.Path, Outcome = "restored", Bytes = 0, WrittenAs = linkWrittenAs,
                        Detail = Joined(linkWritten.Detail, junction && !target.MakesJunctions ? MetadataRules.JunctionMadeAsALink : null),
                        NotApplied = MetadataRules.NotApplied(MetadataRules.Captured(manifest.Metadata), linkWritten.Applied),
                    }));
                    break;
                }

                case EntryKind.Special when fifo:
                    items.Add(Fifo(
                        item, manifest, destination, chosen, displaced, options,
                        await NamesForAsync(item, manifest.Metadata, cancellationToken).ConfigureAwait(false),
                        options.Resume ? LandedFifo(destination) : null));
                    break;

                case EntryKind.Symlink:
                    items.Add(new ReceiptItem
                    {
                        Path = item.Path, Outcome = "skipped", Bytes = 0,
                        Detail = Strings.RestoreExecutor_NoSymlinks,
                    });
                    break;

                default:
                    items.Add(new ReceiptItem
                    {
                        Path = item.Path, Outcome = "skipped", Bytes = 0,
                        Detail = Strings.FormatRestoreExecutor_KindNotMaterialised(manifest.EntryKind),
                    });
                    break;
            }
        }

        _ = await RecordInFlightAsync(keep: 0).ConfigureAwait(false);

        // A stopped run sets no flag: a resume writes into the folders it
        // made and onto the files it landed, which an immutable flag refuses.
        var stopped = cancellationToken.IsCancellationRequested;
        SetFlags(root, flagged, items, stopped);

        // A folder's own metadata goes on last, deepest folder first, once
        // nothing more will land in it (ADR-0086). Every item written into a
        // folder moves its modification time, and permissions that forbid
        // writing would refuse what was still to come, so it cannot go on as
        // the folder is made. A stopped run settles the folders it made too:
        // each is in the receipt, and its item says what it was given.
        foreach (var folder in folders.OrderByDescending(folder => Depth(folder.Item.Path)))
        {
            items[folder.Receipt] = ReadAroundOf([folder.Item.ObjectId], Settle(root, folder, items[folder.Receipt], stopped));
        }

        var receipt = new RestoreReceipt
        {
            SchemaVersion = RestoreReceipt.CurrentSchemaVersion,
            SnapshotId = Convert.ToHexString(plan.SnapshotId.Span).ToLowerInvariant(),
            StartedAt = options.NowUnixMilliseconds,
            CompletedAt = options.NowUnixMilliseconds,
            Items = items,
            Displaced = displaced,
            WrittenTo = root,
            Outcome = Aggregate(items, plan.Items.Count),
            Language = SaidLanguage.Now(),
        };

        // Per item, from the receipt rather than from twenty scattered call
        // sites: the receipt already records every item's outcome, and these
        // records exist to explain the reasoning behind it. Logging the two
        // from one place is what keeps them from ever disagreeing.
        if (_logger.IsEnabled(LogLevel.Debug))
        {
            foreach (var item in items)
            {
                switch (item.Outcome)
                {
                    case "restored":
                        Log.ItemRestored(_logger, new LogPath(item.Path), item.Bytes);
                        break;
                    case "failed":
                        Log.ItemFailed(_logger, new LogPath(item.Path), item.Detail ?? "no reason recorded");
                        break;
                    default:
                        Log.ItemSkipped(_logger, new LogPath(item.Path), item.Detail ?? item.Outcome);
                        break;
                }
            }
        }

        // Guarded, not hoisted: counting three ways over every restored item is
        // real work, and CA1873 is right that an argument is evaluated whether
        // or not anybody is listening.
        if (_logger.IsEnabled(LogLevel.Information))
        {
            var restored = items.Count(item => item.Outcome == "restored");
            var failed = items.Count(item => item.Outcome == "failed");
            var skipped = items.Count(item => item.Outcome is "skipped" or "degraded");
            Log.RestoreComplete(_logger, receipt.Outcome, restored, failed, skipped);
        }

        return receipt;
    }

    /// <summary>
    /// What the folder that names <paramref name="item"/>'s accounts gives
    /// them, where this run would translate one of its ACLs or its security
    /// descriptor by them: a file's, a link's or a special file's folder, a
    /// folder's own tree. Null where it translates neither: a link's ACL,
    /// which Linux keeps on no link, and a descriptor naming no account this
    /// machine does not know, as every one is where it was captured.
    /// </summary>
    private async ValueTask<FolderAccountNames?> NamesForAsync(
        RestorePlanItem item, EntryMetadata metadata, CancellationToken cancellationToken) =>
        item.NamedBy is { } head
        && ((_translatesAcls && item.Kind != EntryKind.Symlink && MetadataRules.HasTranslatableAcl(metadata))
            || _metadata.NamesUnknownAccount(metadata))
            ? await _accountNames.OfAsync(head, cancellationToken).ConfigureAwait(false)
            : null;

    /// <summary>
    /// The receipt's item for a file whose verified content stands at
    /// <paramref name="landing"/>, its captured metadata written back first,
    /// and whether it is degraded, in which case it is no hard-link group's
    /// first name. <paramref name="streamsLeft"/> is what
    /// <see cref="WriteStreamsAsync"/> said of the file's alternate streams,
    /// and <paramref name="names"/> what its folder names the accounts its ACL
    /// names by number, where this run translates it.
    /// </summary>
    private (ReceiptItem Item, IReadOnlyList<string>? NotApplied, bool Degraded) Settle(
        RestorePlanItem item,
        FileVersionManifest manifest,
        string landing,
        ulong length,
        string? writtenAs,
        string? notLinked,
        bool foundInPlace,
        string? streamsLeft,
        FolderAccountNames? names,
        ulong resumedAt = 0,
        IReadOnlyList<ObjectId>? readAroundInRuns = null)
    {
        // Metadata strictly AFTER content (architecture 08 §3): a crash
        // between the two leaves verified content with default metadata,
        // which is recoverable, never the reverse. And outside the landing's
        // catch, because a write the platform refuses leaves that attribute
        // not applied; it does not undo content that landed and verified
        // (ADR-0084).
        var written = _metadata.Write(landing, manifest.Metadata, EntryKind.File, names);
        var streamsWritten = (target.SupportsAlternateStreams || _streamsAsAttributes) && streamsLeft is null;
        var notApplied = MetadataRules.NotApplied(
            MetadataRules.Captured(manifest.Metadata),
            written.Applied | (streamsWritten ? CapturedMetadata.AlternateStreams : CapturedMetadata.None));

        // "degraded", not "restored", wherever a stream did not land: the file
        // on disk is not the file that was captured, and the receipt says so
        // per item, exactly where the shortfall is (RR-6).
        if (streamsLeft is not null)
        {
            return (ReadAroundOf(item.ObjectId, manifest, readAroundInRuns, new ReceiptItem
            {
                Path = item.Path, Outcome = "degraded", Bytes = length, WrittenAs = writtenAs,
                Detail = Joined(notLinked, streamsLeft, written.Detail),
                NotApplied = notApplied,
                FoundInPlace = foundInPlace,
                ResumedAt = resumedAt,
            }), notApplied, true);
        }

        if (manifest.Metadata.AlternateStreams.Count > 0 && !target.SupportsAlternateStreams && !_streamsAsAttributes)
        {
            return (ReadAroundOf(item.ObjectId, manifest, readAroundInRuns, new ReceiptItem
            {
                Path = item.Path, Outcome = "degraded", Bytes = length, WrittenAs = writtenAs,
                Detail = Joined(
                    notLinked,
                    Strings.FormatRestoreExecutor_StreamsNotWritten(manifest.Metadata.AlternateStreams.Count),
                    written.Detail),
                NotApplied = notApplied,
                FoundInPlace = foundInPlace,
                ResumedAt = resumedAt,
            }), notApplied, true);
        }

        return (ReadAroundOf(item.ObjectId, manifest, readAroundInRuns, new ReceiptItem
        {
            Path = item.Path, Outcome = "restored", Bytes = length, WrittenAs = writtenAs,
            Detail = Joined(notLinked, written.Detail), NotApplied = notApplied,
            FoundInPlace = foundInPlace, ResumedAt = resumedAt,
        }), notApplied, false);
    }

    /// <summary>
    /// Whether <paramref name="destination"/> already holds the content
    /// <paramref name="manifest"/> names: a file of its own, not a link, of
    /// its length and hashing to its whole-file hash. Anything the platform
    /// will not let be read is not.
    /// </summary>
    private static async ValueTask<bool> HoldsAsync(
        string destination, FileVersionManifest manifest, CancellationToken cancellationToken)
    {
        var found = new FileInfo(destination);
        if (!found.Exists || found.LinkTarget is not null || (ulong)found.Length != manifest.LogicalLength)
        {
            return false;
        }

        try
        {
            var stream = new FileStream(
                destination, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using (stream.ConfigureAwait(false))
            {
                var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
                return hash.AsSpan().SequenceEqual(manifest.WholeFileHash.Span);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// <paramref name="landed"/>, saying which copies its manifest and
    /// content came from when some came from another than the restore's own
    /// store, and what was wrong with those it was read around (FR-RST-007).
    /// </summary>
    private ReceiptItem ReadAroundOf(ObjectId manifestId, FileVersionManifest manifest, ReceiptItem landed) =>
        ReadAroundOf(manifestId, manifest, readAroundInRuns: null, landed);

    /// <summary>
    /// <paramref name="landed"/>, as the overload above, counting also the
    /// segments only the file's reference runs name that were read around
    /// (<see cref="RunSegmentsReadAroundAsync"/>).
    /// </summary>
    private ReceiptItem ReadAroundOf(
        ObjectId manifestId, FileVersionManifest manifest, IReadOnlyList<ObjectId>? readAroundInRuns, ReceiptItem landed) =>
        ReadAroundOf(manifest.ContentObjects().Prepend(manifestId).Concat(readAroundInRuns ?? []), landed);

    /// <summary>
    /// The segments of a file that only its reference runs name and that
    /// this restore read around, so that its receipt says which copies they
    /// came from (FR-RST-007; ADR-0202). A manifest that lists runs names
    /// none of its segments, so they are found by walking its runs again:
    /// only when something was read around at all, since that is a read of
    /// each run.
    /// </summary>
    private async ValueTask<IReadOnlyList<ObjectId>> RunSegmentsReadAroundAsync(
        FileVersionManifest manifest, CancellationToken cancellationToken)
    {
        if (manifest.ReferenceRuns.Count == 0 || reader.ReadAround.Count == 0)
        {
            return [];
        }

        List<ObjectId> readAround = [];
        try
        {
            await foreach (var run in ReferenceRunReader.ReadAsync(manifest, reader.ReadReferenceRunAsync, cancellationToken)
                .ConfigureAwait(false))
            {
                foreach (var reference in run.SegmentReferences)
                {
                    if (reader.TryGetReadAround(reference.ObjectId, out _))
                    {
                        readAround.Add(reference.ObjectId);
                    }
                }
            }
        }
        catch (ManifestValidationException)
        {
            // The file restored through these runs moments ago; one that will
            // not read now names what it can, and the restore stands.
        }

        return readAround;
    }

    /// <summary>
    /// Writes each alternate stream <paramref name="manifest"/> carries onto
    /// the file at <paramref name="landing"/> where the target keeps them,
    /// read and proved like a segment; one that already stands there as
    /// captured is left, and read from nowhere. Where the target keeps them
    /// as attributes instead, each is written as the attribute of its name
    /// (ADR-0179). Null when every one stands as captured, or the target
    /// keeps none; otherwise which do not, and why.
    /// </summary>
    /// <remarks>
    /// Before the file's times, which writing a stream moves, and after its
    /// content landed, so a run cut short between the two leaves a whole file
    /// a resume finds in place and gives its streams. Before the file's own
    /// attributes and permissions too, which may forbid the write.
    /// </remarks>
    private async ValueTask<string?> WriteStreamsAsync(
        string landing, FileVersionManifest manifest, CancellationToken cancellationToken)
    {
        if (_streamsAsAttributes)
        {
            var unkept = await AlternateStreams.WriteBackAsAttributesAsync(
                landing,
                manifest.Metadata,
                ReadStreamAsync,
                new AttributeLimits(target.AttributesTakeNamespaces, target.MaxAttributeNameBytes, target.MaxAttributeValueBytes),
                cancellationToken).ConfigureAwait(false);
            return unkept.Count == 0 ? null : string.Join("; ", unkept.Select(Strings.FormatRestoreExecutor_StreamUnkept));
        }

        if (!target.SupportsAlternateStreams)
        {
            return null;
        }

        List<string>? left = null;
        foreach (var stream in manifest.Metadata.AlternateStreams)
        {
            if (await WriteStreamAsync(landing, stream, cancellationToken).ConfigureAwait(false) is { } why)
            {
                (left ??= []).Add(why);
            }
        }

        return left is null ? null : string.Join("; ", left);
    }

    /// <summary>The content of the stream record <paramref name="objectId"/>, or null and why it would not read.</summary>
    private async ValueTask<(byte[]? Content, string? Unread)> ReadStreamAsync(
        ObjectId objectId, CancellationToken cancellationToken)
    {
        RecordReadResult read;
        try
        {
            read = await reader.ReadSegmentAsync(objectId, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException exception)
        {
            return (null, exception.Message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The file has landed, so it is still accounted for; the loop's
            // own check ends the run.
            return (null, Strings.RestoreExecutor_Cancelled);
        }

        return read.Outcome == RecordReadOutcome.Ok ? (read.Plaintext!, null) : (null, Strings.FormatRestoreExecutor_StreamRecordRead(read.Outcome));
    }

    /// <summary>Writes <paramref name="stream"/> onto the file at <paramref name="landing"/>; null when it stands as captured, or why it does not.</summary>
    private async ValueTask<string?> WriteStreamAsync(
        string landing, AlternateStreamEntry stream, CancellationToken cancellationToken)
    {
        if (!AlternateStreams.TryName(stream.Name.Span, out var name, out var refused))
        {
            return Strings.FormatRestoreExecutor_StreamNotWritten(System.Text.Encoding.UTF8.GetString(stream.Name.Span), refused);
        }

        if (_streams.Read(landing, name, stream.Length) is { } standing
            && reader.Proves(new SegmentReference(0, (long)stream.Length, stream.ObjectId), standing))
        {
            return null;
        }

        var (content, unread) = await ReadStreamAsync(stream.ObjectId, cancellationToken).ConfigureAwait(false);
        if (content is null)
        {
            return Strings.FormatRestoreExecutor_StreamNotWritten(name, unread);
        }

        return _streams.Write(landing, name, content) is { } why
            ? Strings.FormatRestoreExecutor_StreamNotWritten(name, why)
            : null;
    }

    /// <summary>
    /// <paramref name="landed"/>, saying which copies the records
    /// <paramref name="objectIds"/> came from when some came from another
    /// than the restore's own store, and what was wrong with those passed
    /// over (FR-RST-007).
    /// </summary>
    private ReceiptItem ReadAroundOf(IEnumerable<ObjectId> objectIds, ReceiptItem landed)
    {
        var around = new List<RecordReadAround>();
        foreach (var objectId in objectIds)
        {
            if (reader.TryGetReadAround(objectId, out var readAround))
            {
                around.Add(readAround);
            }
        }

        if (around.Count == 0)
        {
            return landed;
        }

        // Damage and unreadable copies are what a person needs to hear of. A
        // copy that simply did not hold the blob —
        // a destination not yet caught up — is where the bytes were never
        // going to come from.
        List<string> faults =
        [
            .. around
                .SelectMany(readAround => readAround.PassedOver)
                .Where(refusal => refusal.Fault is CopyFault.Damaged or CopyFault.Unreadable)
                .Select(refusal => $"{refusal.Source}: {refusal.Detail}")
                .Distinct(StringComparer.Ordinal),
        ];

        return landed with
        {
            ReadFrom = [.. around.Select(readAround => readAround.ReadFrom).Distinct(StringComparer.Ordinal)],
            ReadAround = faults.Count == 0 ? null : faults,
        };
    }

    /// <summary>
    /// A folder the run made or found, and what it is given once nothing more
    /// will land in it. Everything captured with it is kept as flags, for the
    /// receipt; of the values, only those the rule can apply, so a tree of
    /// many folders holds no descriptors or streams it will not write.
    /// </summary>
    /// <param name="Receipt">Where its item is in the receipt.</param>
    /// <param name="Item">The plan's item.</param>
    /// <param name="Destination">Where it was made.</param>
    /// <param name="Found">Whether a folder already stood there.</param>
    /// <param name="Captured">What was captured with it.</param>
    /// <param name="Values">The captured values the rule can apply, or null when its record would not read.</param>
    /// <param name="Unread">Why its record would not read.</param>
    /// <param name="Names">What its own tree names the accounts its ACLs name by number, where this run translates them.</param>
    private sealed record Folder(
        int Receipt,
        RestorePlanItem Item,
        string Destination,
        bool Found,
        CapturedMetadata Captured,
        EntryMetadata? Values,
        string? Unread,
        FolderAccountNames? Names);

    /// <summary>
    /// A folder's own captured metadata, from the head of its tree, or why
    /// it could not be had.
    /// </summary>
    private static (EntryMetadata? Captured, string? Unread) OwnMetadata(RecordReadResult read)
    {
        if (read.Outcome != RecordReadOutcome.Ok)
        {
            return (null, Strings.FormatRestoreExecutor_ManifestRead(read.Outcome));
        }

        try
        {
            return (TreeManifestCodec.Decode(read.Plaintext!).Metadata ?? EntryMetadata.Empty, null);
        }
        catch (FormatException exception)
        {
            return (null, exception.Message);
        }
    }

    /// <summary>How many folders deep <paramref name="path"/> lies.</summary>
    private static int Depth(string path) => path.Count(character => character == '/');

    /// <summary>
    /// The receipt's item for <paramref name="folder"/>, once it has been
    /// given what it may be given (ADR-0086).
    /// </summary>
    /// <remarks>
    /// A folder whose record would not read is still made, because it holds
    /// what restored under it; what it carried is unknown, so the item says
    /// why rather than listing anything. A folder that was already there
    /// keeps its own metadata, and so does anything that has taken the place
    /// of the one the run made. Either way nothing captured was applied, and
    /// the item lists all of it.
    /// </remarks>
    private ReceiptItem Settle(string root, Folder folder, ReceiptItem made, bool stopped)
    {
        if (folder.Values is not { } values)
        {
            return made with
            {
                Detail = Strings.FormatRestoreExecutor_FolderMetadataUnread(folder.Unread),
            };
        }

        var none = MetadataRules.NotApplied(folder.Captured, CapturedMetadata.None);
        if (folder.Found)
        {
            return made with { Detail = Strings.RestoreExecutor_FolderFound, NotApplied = none };
        }

        if (!IsStillTheFolderMade(root, folder.Item.Path, folder.Destination))
        {
            return made with
            {
                Detail = Strings.RestoreExecutor_FolderReplaced,
                NotApplied = none,
            };
        }

        // Its flags last: an immutable folder refuses its own times too.
        var written = _metadata.Write(folder.Destination, values, EntryKind.DirectoryPlaceholder, folder.Names);
        var flags = stopped ? FileFlagBits.None : _metadata.WriteFlags(folder.Destination, values.FileFlags, EntryKind.DirectoryPlaceholder);
        return made with
        {
            Detail = Joined(written.Detail, MetadataRules.FileFlagsNotApplied(values.FileFlags, flags)),
            NotApplied = MetadataRules.NotApplied(folder.Captured, written.Applied),
        };
    }

    /// <summary>
    /// Whether what stands at <paramref name="destination"/> is still the
    /// folder this run made there for <paramref name="path"/>: reached
    /// without leaving the root through a link, a folder, and not itself a
    /// link.
    /// </summary>
    /// <remarks>
    /// A folder's metadata goes on at the end of the run, so an account that
    /// can write beside it has had the whole run to put something else in
    /// its place. Written through a link, the folder's permissions and times
    /// would land on whatever the link points at.
    /// </remarks>
    private static bool IsStillTheFolderMade(string root, string path, string destination) =>
        TryResolve(root, path, out var resolved, out _)
        && string.Equals(resolved, destination, StringComparison.Ordinal)
        && new DirectoryInfo(destination) is { Exists: true, LinkTarget: null };

    /// <summary>Reduces the item outcomes to what the restore as a whole achieved.</summary>
    /// <param name="items">Every item's outcome.</param>
    /// <param name="planned">How many items the plan held.</param>
    /// <returns>The aggregate.</returns>
    /// <remarks>
    /// A skipped or degraded item makes the restore
    /// <see cref="RestoreOutcome.Partial"/>. The plan declaring in advance
    /// that a symlink cannot be materialised on this target — or that a
    /// file's alternate streams cannot be written back — is a reason the
    /// shortfall is expected; it is not a reason to report that nothing is
    /// missing. What the operator needs to know is that the tree they
    /// restored is not the tree that was captured.
    /// </remarks>
    private static RestoreOutcome Aggregate(List<ReceiptItem> items, int planned)
    {
        if (items.Any(item => item.Outcome == "failed"))
        {
            return RestoreOutcome.Failed;
        }

        if (items.Count != planned)
        {
            return RestoreOutcome.Cancelled;
        }

        return items.Any(item => item.Outcome is "skipped" or "degraded")
            ? RestoreOutcome.Partial
            : RestoreOutcome.Complete;
    }

    /// <summary>
    /// The beside-name for a restored copy the write-beside policy keeps next
    /// to an existing file: <c>name (restored 2026-08-18).ext</c>, deduped
    /// with <c>-2</c>, <c>-3</c>… and capped rather than unbounded. Built
    /// from the already-resolved destination's directory plus one new final
    /// component — no repository text enters it, so containment holds by
    /// construction.
    /// </summary>
    private static bool TryBesideName(
        string destination, ulong nowUnixMilliseconds, RestoreTargetProfile target, out string landing, out string refusal)
    {
        landing = string.Empty;
        refusal = string.Empty;

        var date = DateTimeOffset.FromUnixTimeMilliseconds((long)nowUnixMilliseconds)
            .UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        if (FreeBesideName(destination, date, target) is { } free)
        {
            landing = free;
            return true;
        }

        refusal = Strings.RestoreExecutor_BesideFull;
        return false;
    }

    /// <summary>
    /// Where a copy kept beside <paramref name="destination"/> on
    /// <paramref name="date"/> lands: the first of its dated name and the
    /// <c>-2</c> to <c>-100</c> after it that nothing stands at, or
    /// <see langword="null"/> where every one is taken. The plan judges the
    /// name a run takes here, so the two cannot disagree (ADR-0170 Amendment
    /// 12).
    /// </summary>
    internal static string? FreeBesideName(string destination, string date, RestoreTargetProfile target)
    {
        var directory = Path.GetDirectoryName(destination)!;
        for (var attempt = 1; attempt <= 100; attempt++)
        {
            var mark = attempt == 1 ? date : $"{date}-{attempt}";
            var candidate = Path.Combine(directory, BesideName(destination, mark, target));
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>
    /// The name a copy written beside <paramref name="destination"/> carries
    /// for <paramref name="mark"/>: the file's stem, <c> (restored </c>, the
    /// mark, <c>)</c> and the file's extension. Where that passes the limit
    /// <paramref name="target"/> states on one name, the stem keeps as much of
    /// itself as fits, cut where a whole character ends (ADR-0173 Amendment
    /// 2): the file's own name fits there, and the copy would otherwise fail
    /// for a name the run chose. Where even an empty stem would not fit, the
    /// stem is left whole and the target refuses the name.
    /// </summary>
    internal static string BesideName(string destination, string mark, RestoreTargetProfile target)
    {
        var stem = Path.GetFileNameWithoutExtension(destination);
        var tail = $" (restored {mark}){Path.GetExtension(destination)}";
        if (!HoldsAsOneName(stem + tail, target) && HoldsAsOneName(tail, target))
        {
            var starts = System.Globalization.StringInfo.ParseCombiningCharacters(stem);
            var kept = starts.Length - 1;
            while (kept > 0 && !HoldsAsOneName(stem[..starts[kept]] + tail, target))
            {
                kept--;
            }

            stem = stem[..starts[kept]];
        }

        return stem + tail;
    }

    /// <summary>
    /// Whether <paramref name="target"/> holds <paramref name="name"/> as one
    /// name by the limits it states: bytes in UTF-8 and UTF-16 units where it
    /// states them, and Windows' rules where it names by them. A target that
    /// states none holds any.
    /// </summary>
    private static bool HoldsAsOneName(string name, RestoreTargetProfile target) =>
        (target.MaxNameBytes is not { } most || System.Text.Encoding.UTF8.GetByteCount(name) <= most)
        && (target.MaxNameUnits is not { } units || name.Length <= units)
        && (!target.WindowsNamingRules || RestorePaths.IsWindowsName(name, out _));

    /// <summary>
    /// The copies written beside <paramref name="destination"/> under the
    /// names <see cref="TryBesideName"/> gives, whatever day they were
    /// written, in name order. Its folder is listed once a run, in
    /// <paramref name="listed"/>; one that will not list holds none.
    /// </summary>
    private static IEnumerable<string> BesideCopies(
        string destination, RestoreTargetProfile target, ConcurrentDictionary<string, string[]> listed)
    {
        var directory = Path.GetDirectoryName(destination)!;
        if (!listed.TryGetValue(directory, out var names))
        {
            try
            {
                names = [.. Directory.EnumerateFiles(directory).Select(path => Path.GetFileName(path))];
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                names = [];
            }

            listed[directory] = names;
        }

        // Read back by the mark, then held to the whole name the mark gives,
        // so a copy whose stem was cut to fit is found by the same cut.
        const string Opening = " (restored ";
        var closing = ")" + Path.GetExtension(destination);
        return names
            .Where(name => name.EndsWith(closing, StringComparison.Ordinal)
                && name.LastIndexOf(Opening, StringComparison.Ordinal) is var at and >= 0
                && at + Opening.Length <= name.Length - closing.Length
                && name[(at + Opening.Length)..^closing.Length] is var mark
                && IsBesideMark(mark)
                && string.Equals(name, BesideName(destination, mark, target), StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(name => Path.Combine(directory, name));
    }

    /// <summary>
    /// Whether <paramref name="mark"/> is what <see cref="TryBesideName"/>
    /// writes after "restored ": a date, alone or with a counter from 2 to
    /// 100 written as it writes one.
    /// </summary>
    private static bool IsBesideMark(string mark)
    {
        if (mark.Length < 10 || !DateTime.TryParseExact(
            mark[..10], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out _))
        {
            return false;
        }

        if (mark.Length == 10)
        {
            return true;
        }

        return mark[10] == '-'
            && int.TryParse(mark[11..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var counter)
            && counter is >= 2 and <= 100
            && string.Equals(mark[11..], counter.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    /// <summary>The receipt's repository-relative rendering of a beside landing.</summary>
    private static string BesidePath(string itemPath, string landing)
    {
        var leaf = Path.GetFileName(landing);
        var separator = itemPath.LastIndexOf('/');
        return separator < 0 ? leaf : itemPath[..(separator + 1)] + leaf;
    }

    /// <summary>
    /// Resolves one repository path under <paramref name="root"/> by the rule
    /// every way of restoring holds to (<see cref="RestorePaths"/>;
    /// ADR-0152), with the refusal in the receipt's words.
    /// </summary>
    /// <param name="root">The already-resolved containment root.</param>
    /// <param name="path">The repository-supplied path. Untrusted.</param>
    /// <param name="destination">The resolved destination when this returns true.</param>
    /// <param name="refusal">Why it was refused, for the receipt.</param>
    /// <returns><see langword="true"/> when the path is safe to materialise.</returns>
    internal static bool TryResolve(
        string root, string path, out string destination, out string refusal)
    {
        if (RestorePaths.TryResolve(root, path, out destination, out var reason))
        {
            refusal = string.Empty;
            return true;
        }

        refusal = $"refused: {reason}";
        return false;
    }

    /// <summary>
    /// The receipt of a run refused before it wrote anything: every item the
    /// plan names failed, each saying why, so the receipt answers for the
    /// whole plan as a run's always does.
    /// </summary>
    private static RestoreReceipt Refused(
        RestorePlan plan, string root, RestoreExecutionOptions options, string refusal)
    {
        List<ReceiptItem> items =
        [
            .. plan.Items.Select(item => new ReceiptItem
            {
                Path = item.Path, Outcome = "failed", Bytes = 0, Detail = refusal,
            }),
        ];
        return new RestoreReceipt
        {
            SchemaVersion = RestoreReceipt.CurrentSchemaVersion,
            SnapshotId = Convert.ToHexString(plan.SnapshotId.Span).ToLowerInvariant(),
            StartedAt = options.NowUnixMilliseconds,
            CompletedAt = options.NowUnixMilliseconds,
            Items = items,
            Displaced = [],
            WrittenTo = root,
            Outcome = Aggregate(items, plan.Items.Count),
            Language = SaidLanguage.Now(),
        };
    }

    /// <summary>
    /// Where <paramref name="path"/>'s file is moved aside to: this run's own
    /// folder in the displaced store, resolved under <paramref name="chosen"/>
    /// as a restored path is (ADR-0152 Amendment 2). The store's name is fixed,
    /// so a repository can restore a link there, and with the run's folder as
    /// the root that link would be followed as a root's own links are, taking
    /// the person's file wherever it leads.
    /// </summary>
    private static bool TryDisplace(
        string chosen, string path, RestoreExecutionOptions options, out string refuge, out string refusal) =>
        TryResolve(chosen, $"{options.DisplacedDirectory}/{options.RunId}/{path}", out refuge, out refusal);

    /// <summary>
    /// Makes the later name <paramref name="item"/> of a hard-link group a
    /// further name for the file <paramref name="first"/> landed as
    /// (ADR-0102), meeting the existing-file policy at its destination as a
    /// file would. Answers the item's receipt entry: restored as a link, or
    /// failed by the policy. Answers null where the target would not make the
    /// link, so the caller restores the name as a file of its own.
    /// </summary>
    /// <remarks>
    /// The file's metadata is the file's, written once with its first name,
    /// so a later name lists what that file did not get. Nothing is read or
    /// verified for it: it is the file that was.
    /// </remarks>
    private ReceiptItem? Link(
        RestorePlanItem item, string destination, LandedName first, string chosen, List<string> displaced,
        RestoreExecutionOptions options)
    {
        if (Directory.Exists(destination))
        {
            return new ReceiptItem
            {
                Path = item.Path, Outcome = "failed", Bytes = 0,
                Detail = Strings.RestoreExecutor_DirectoryInTheWay,
            };
        }

        var landing = destination;
        string? writtenAs = null;
        try
        {
            if (File.Exists(destination))
            {
                switch (options.ExistingDestination)
                {
                    case ExistingDestinationPolicy.Fail:
                        return new ReceiptItem
                        {
                            Path = item.Path, Outcome = "failed", Bytes = 0,
                            Detail = Strings.RestoreExecutor_FileInTheWay,
                        };

                    case ExistingDestinationPolicy.Preserve:
                        if (!TryDisplace(chosen, item.Path, options, out var refuge, out var refusal))
                        {
                            return new ReceiptItem { Path = item.Path, Outcome = "failed", Bytes = 0, Detail = refusal };
                        }

                        if (MoveAside(destination, refuge) is { } notMoved)
                        {
                            return new ReceiptItem { Path = item.Path, Outcome = "failed", Bytes = 0, Detail = NotMovedAside(notMoved) };
                        }

                        displaced.Add(item.Path);
                        Log.DisplacedExisting(_logger, new LogPath(destination), new LogPath(refuge));
                        break;

                    case ExistingDestinationPolicy.WriteBeside:
                        if (!TryBesideName(destination, options.NowUnixMilliseconds, target, out landing, out var besideRefusal))
                        {
                            return new ReceiptItem { Path = item.Path, Outcome = "failed", Bytes = 0, Detail = besideRefusal };
                        }

                        writtenAs = BesidePath(item.Path, landing);
                        Log.WroteBeside(_logger, new LogPath(destination), new LogPath(landing));
                        break;

                    default: // Replace
                        File.Delete(destination);
                        break;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new ReceiptItem { Path = item.Path, Outcome = "failed", Bytes = 0, Detail = exception.Message };
        }

        if (!_makeLink(first.Landing, landing))
        {
            return null;
        }

        return new ReceiptItem
        {
            Path = item.Path, Outcome = "restored", Bytes = (ulong)new FileInfo(landing).Length, WrittenAs = writtenAs,
            NotApplied = first.NotApplied, LinkedTo = first.Path,
        };
    }

    /// <summary>
    /// Makes the FIFO a snapshot records at <paramref name="destination"/>,
    /// under the existing-destination policy as a link is made, and gives it
    /// its captured metadata (ADR-0026 §4, amended 2026-12).
    /// </summary>
    /// <remarks>
    /// Nothing here opens the FIFO, since an open waits for its other end:
    /// its owner, mode, attributes and times are each set by a call that
    /// names it. Its flags are not given, because Linux sets them through a
    /// descriptor, and the item says so.
    /// </remarks>
    private ReceiptItem Fifo(
        RestorePlanItem item, FileVersionManifest manifest, string destination, string chosen, List<string> displaced,
        RestoreExecutionOptions options, FolderAccountNames? names, string? landed)
    {
        if (landed is { } standing)
        {
            var kept = _metadata.Write(standing, manifest.Metadata, EntryKind.Special, names);
            return ReadAroundOf(item.ObjectId, manifest, new ReceiptItem
            {
                Path = item.Path, Outcome = "restored", Bytes = 0,
                WrittenAs = string.Equals(standing, destination, StringComparison.Ordinal) ? null : BesidePath(item.Path, standing),
                Detail = Joined(kept.Detail, WantedFlags(manifest) != FileFlagBits.None ? Strings.RestoreExecutor_FifoFlagsNotGiven : null),
                NotApplied = MetadataRules.NotApplied(MetadataRules.Captured(manifest.Metadata), kept.Applied),
                FoundInPlace = true,
            });
        }

        if (Directory.Exists(destination))
        {
            return new ReceiptItem
            {
                Path = item.Path, Outcome = "failed", Bytes = 0,
                Detail = Strings.RestoreExecutor_DirectoryInTheWay,
            };
        }

        var landing = destination;
        string? writtenAs = null;
        try
        {
            if (File.Exists(destination))
            {
                switch (options.ExistingDestination)
                {
                    case ExistingDestinationPolicy.Fail:
                        return new ReceiptItem
                        {
                            Path = item.Path, Outcome = "failed", Bytes = 0,
                            Detail = Strings.RestoreExecutor_SomethingInTheWay,
                        };

                    case ExistingDestinationPolicy.Preserve:
                        if (!TryDisplace(chosen, item.Path, options, out var refuge, out var refusal))
                        {
                            return new ReceiptItem { Path = item.Path, Outcome = "failed", Bytes = 0, Detail = refusal };
                        }

                        if (MoveAside(destination, refuge) is { } notMoved)
                        {
                            return new ReceiptItem { Path = item.Path, Outcome = "failed", Bytes = 0, Detail = NotMovedAside(notMoved) };
                        }

                        displaced.Add(item.Path);
                        Log.DisplacedExisting(_logger, new LogPath(destination), new LogPath(refuge));
                        break;

                    case ExistingDestinationPolicy.WriteBeside:
                        if (!TryBesideName(destination, options.NowUnixMilliseconds, target, out landing, out var besideRefusal))
                        {
                            return new ReceiptItem { Path = item.Path, Outcome = "failed", Bytes = 0, Detail = besideRefusal };
                        }

                        writtenAs = BesidePath(item.Path, landing);
                        Log.WroteBeside(_logger, new LogPath(destination), new LogPath(landing));
                        break;

                    default: // Replace
                        File.Delete(destination);
                        break;
                }
            }

            if (SpecialFiles.TryMakeFifo(landing) is { } refused)
            {
                return new ReceiptItem { Path = item.Path, Outcome = "failed", Bytes = 0, Detail = refused };
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new ReceiptItem { Path = item.Path, Outcome = "failed", Bytes = 0, Detail = exception.Message };
        }

        var written = _metadata.Write(landing, manifest.Metadata, EntryKind.Special, names);
        return ReadAroundOf(item.ObjectId, manifest, new ReceiptItem
        {
            Path = item.Path, Outcome = "restored", Bytes = 0, WrittenAs = writtenAs,
            Detail = Joined(written.Detail, WantedFlags(manifest) != FileFlagBits.None ? Strings.RestoreExecutor_FifoFlagsNotGiven : null),
            NotApplied = MetadataRules.NotApplied(MetadataRules.Captured(manifest.Metadata), written.Applied),
        });
    }

    // A file may be in flight beside others only while what it holds is
    // bounded by a stated number (ADR-0230 §1, §6): one segment of at most
    // this, and no more than eight files at once (§2).
    private const ulong SmallFileBound = 1 << 20;
    private const int MostSmallFilesAtOnce = 8;

    /// <summary>
    /// The flags <paramref name="manifest"/> keeps in metadata key 11 or names
    /// in its capture diagnostics (ADR-0180 Amendments 1 and 3).
    /// </summary>
    private static FileFlagBits WantedFlags(FileVersionManifest manifest) =>
        MetadataRules.FileFlagsOf(manifest.Metadata, manifest.CaptureDiagnostics);

    /// <summary>
    /// Notes in <paramref name="flagged"/> that the item about to be the
    /// receipt's <paramref name="receipt"/>th landed at
    /// <paramref name="landing"/> with <paramref name="wanted"/> flags, for
    /// <see cref="SetFlags"/>. A later name of a hard-link group
    /// <paramref name="shares"/> its first name's file, whose flags are set
    /// once.
    /// </summary>
    private static void Flag(
        List<Flagged> flagged, int receipt, string path, string? writtenAs, string landing, FileFlagBits wanted, EntryKind kind,
        string? shares = null)
    {
        if (wanted != FileFlagBits.None)
        {
            flagged.Add(new Flagged(receipt, path, writtenAs, landing, wanted, kind, shares));
        }
    }

    /// <summary>
    /// Gives each file and link the run landed the flags it was captured
    /// with, as far as the target sets them, and says beside each item which
    /// did not land (ADR-0180 Amendment 4).
    /// </summary>
    /// <remarks>
    /// Once every item has landed and before any folder settles: an immutable
    /// or append-only file takes no further name, and an immutable one no
    /// further write. A later name of a hard-link group says what its first
    /// name's file was given. What stands where an item landed is held to
    /// what it landed as, reached without leaving the root through a link,
    /// as a folder is before it settles, because the run has been long.
    /// </remarks>
    private void SetFlags(string root, List<Flagged> flagged, List<ReceiptItem> items, bool stopped)
    {
        var given = new Dictionary<string, FileFlagBits>(StringComparer.Ordinal);
        foreach (var entry in flagged)
        {
            FileFlagBits landed;
            if (stopped)
            {
                landed = FileFlagBits.None;
            }
            else if (entry.Shares is { } first)
            {
                landed = given.GetValueOrDefault(first) & entry.Wanted;
            }
            else
            {
                landed = IsStillWhatLanded(root, entry)
                    ? _metadata.WriteFlags(entry.Landing, entry.Wanted, entry.Kind)
                    : FileFlagBits.None;
                given[entry.Landing] = landed;
            }

            var item = items[entry.Receipt];
            items[entry.Receipt] = item with { Detail = Joined(item.Detail, MetadataRules.FileFlagsNotApplied(entry.Wanted, landed)) };
        }
    }

    /// <summary>
    /// Whether what stands where <paramref name="entry"/> landed is still
    /// what the run landed there: reached without leaving the root through a
    /// link, beside where its path resolves, and a file of its own or a
    /// link, as it was.
    /// </summary>
    private static bool IsStillWhatLanded(string root, Flagged entry) =>
        TryResolve(root, entry.Path, out var resolved, out _)
        && string.Equals(Path.GetDirectoryName(resolved), Path.GetDirectoryName(entry.Landing), StringComparison.Ordinal)
        && (entry.WrittenAs is not null || string.Equals(resolved, entry.Landing, StringComparison.Ordinal))
        && new FileInfo(entry.Landing) is var info
        && (entry.Kind == EntryKind.Symlink ? info.LinkTarget is not null : info is { Exists: true, LinkTarget: null });

    /// <summary>
    /// Whether <paramref name="target"/> makes the link
    /// <paramref name="manifest"/> describes as a junction, which it does
    /// whether or not the account may make a symbolic link: a junction needs
    /// no privilege (ADR-0183 Amendment 4).
    /// </summary>
    private static bool MadeAJunction(FileVersionManifest manifest, ReadOnlyMemory<byte> linkTarget, RestoreTargetProfile target) =>
        target.MakesJunctions
        && MountPoints.IsJunction(manifest.LinkForm, manifest.CaptureDiagnostics, System.Text.Encoding.UTF8.GetString(linkTarget.Span));

    /// <summary>
    /// What the platform said in refusing <paramref name="write"/>, or null
    /// when it was done: a refusal where something already stands fails the
    /// item it meets, not the run (ADR-0180 Amendment 7).
    /// </summary>
    private static string? Refusal(Action write)
    {
        try
        {
            write();
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return exception.Message;
        }
    }

    /// <summary>
    /// Removes the spool a failed item wrote, and names it where its folder
    /// will not let it go: an append-only folder lets a name be made in it
    /// and none removed, so the person who clears the flag knows what to take
    /// away (ADR-0180 Amendment 7).
    /// </summary>
    private static string? LeftBehind(string spool) =>
        File.Exists(spool) && Refusal(() => File.Delete(spool)) is { } refused
            ? Strings.FormatRestoreExecutor_SpoolStays(Path.GetFileName(spool), refused)
            : null;

    /// <summary>
    /// Moves what stands at <paramref name="destination"/> aside to
    /// <paramref name="refuge"/>, making its folders first, and says what the
    /// platform said where it refused. A refused move leaves nothing of its
    /// own under the displaced folder (ADR-0180 Amendment 10).
    /// </summary>
    /// <remarks>
    /// The move is a rename onto a refuge nothing stands at. A move that may
    /// not replace its refuge links it first and copies where the link is
    /// refused, so a flag that then refuses the removal of what stands left
    /// the copy behind, flags and all on macOS. Across volumes a rename is a
    /// copy still, and a copy the move made is removed where it can be. So are
    /// the folders the move made, deepest first; one another move made, or
    /// that holds anything, stays.
    /// </remarks>
    internal static string? MoveAside(string destination, string refuge)
    {
        // What already stands at this run's refuge is not the move's to
        // replace.
        if (Stands(refuge))
        {
            return Strings.FormatRestoreExecutor_RefugeTaken(refuge);
        }

        var made = new List<string>();
        for (var folder = Path.GetDirectoryName(refuge); folder is not null && !Directory.Exists(folder); folder = Path.GetDirectoryName(folder))
        {
            made.Add(folder);
        }

        var refused = Refusal(() =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(refuge)!);
            File.Move(destination, refuge, overwrite: true);
        });
        if (refused is not null)
        {
            // What stands is still where it stood, so a copy at the refuge is
            // only ever the move's own.
            if (Stands(refuge) && Stands(destination))
            {
                _ = Refusal(() => File.Delete(refuge));
            }

            foreach (var folder in made)
            {
                if (Refusal(() => Directory.Delete(folder)) is not null)
                {
                    break;
                }
            }
        }

        return refused;
    }

    /// <summary>Whether a file, a folder or a link, followed or not, stands at <paramref name="path"/>.</summary>
    private static bool Stands(string path) =>
        File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget is not null;

    /// <summary>The item's reason when what stands at its destination was not moved aside.</summary>
    private static string NotMovedAside(string refusal) => Strings.FormatRestoreExecutor_NotMovedAside(refusal);

    /// <summary>A whole run's refusal, when its own folder could not be made.</summary>
    private static string NothingWritten(string refusal) => Strings.FormatRestoreExecutor_NothingWritten(refusal);

    /// <summary>The parts of an item's detail there are, joined, or null when there are none.</summary>
    private static string? Joined(params string?[] parts) =>
        parts.Where(part => part is not null).ToList() is { Count: > 0 } present ? string.Join("; ", present) : null;

    /// <summary>The first name of a hard-link group the run landed, which its later names are made again.</summary>
    /// <param name="Key">What a later name must agree on with it (<see cref="HardLinkGroups.KeyOf"/>).</param>
    /// <param name="Path">Its path in the snapshot.</param>
    /// <param name="Landing">Where it landed.</param>
    /// <param name="NotApplied">What its file did not get back, which every name of it shares.</param>
    private sealed record LandedName(string Key, string Path, string Landing, IReadOnlyList<string>? NotApplied);

    /// <summary>What writing a file's content came to: the engine's result, or the fault that stopped it.</summary>
    private readonly record struct Assembled(RestoreResult? Result, string? Fault);

    /// <summary>A small file whose content is being written while the run goes on (ADR-0230 §1).</summary>
    /// <param name="Item">Its plan item.</param>
    /// <param name="Manifest">Its manifest.</param>
    /// <param name="Destination">Where it lands.</param>
    /// <param name="Spool">Where its content is written first.</param>
    /// <param name="Content">The writing, which answers what it came to, or null where the run was stopped in it.</param>
    private sealed record InFlight(
        RestorePlanItem Item, FileVersionManifest Manifest, string Destination, string Spool, Task<Assembled?> Content);

    /// <summary>
    /// The small files in flight, oldest first. Disposed with files still in
    /// it, which only a fault the run does not contain leaves, it waits for
    /// each to stop writing and removes its spool.
    /// </summary>
    private sealed class FilesInFlight : IAsyncDisposable
    {
        private readonly Queue<InFlight> _files = new();

        public int Count => _files.Count;

        public void Add(InFlight file) => _files.Enqueue(file);

        public bool TryTake([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out InFlight? file) =>
            _files.TryDequeue(out file);

        /// <summary>
        /// Whether a file in flight writes <paramref name="destination"/> or
        /// <paramref name="spool"/>, or lands where either is, under any
        /// folding of case or normalisation a target may apply.
        /// </summary>
        public bool Writes(string destination, string spool)
        {
            if (_files.Count == 0)
            {
                return false;
            }

            foreach (var flying in _files)
            {
                if (OneName(flying.Destination, destination) || OneName(flying.Spool, spool)
                    || OneName(flying.Spool, destination) || OneName(flying.Destination, spool))
                {
                    return true;
                }
            }

            return false;
        }

        public async ValueTask DisposeAsync()
        {
            while (_files.TryDequeue(out var abandoned))
            {
                await ((Task)abandoned.Content).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                _ = LeftBehind(abandoned.Spool);
            }
        }

        // Asked of every file the run starts, on the run's own task, so a
        // name of plain ASCII is compared as it stands.
        private static bool OneName(string first, string second) =>
            string.Equals(first, second, StringComparison.OrdinalIgnoreCase)
            || ((!System.Text.Ascii.IsValid(first) || !System.Text.Ascii.IsValid(second))
                && string.Equals(
                    first.Normalize(System.Text.NormalizationForm.FormC),
                    second.Normalize(System.Text.NormalizationForm.FormC),
                    StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A file or link the run landed with flags, which <see cref="SetFlags"/> gives them.</summary>
    /// <param name="Receipt">Its item's place in the receipt.</param>
    /// <param name="Path">Its path in the snapshot.</param>
    /// <param name="WrittenAs">The name it was written beside under, or null.</param>
    /// <param name="Landing">Where it landed.</param>
    /// <param name="Wanted">The flags it was captured with.</param>
    /// <param name="Kind">A file or a link.</param>
    /// <param name="Shares">Where its hard-link group's first name landed, whose file it is, or null.</param>
    private sealed record Flagged(
        int Receipt, string Path, string? WrittenAs, string Landing, FileFlagBits Wanted, EntryKind Kind, string? Shares);
}
