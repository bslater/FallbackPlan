using Bodu;
using FallbackPlan.Domain;
using System.Text.Json;
using System.Text.Json.Serialization;
using FallbackPlan.Domain.Jobs;
using FallbackPlan.Application.Resources;

namespace FallbackPlan.Application;

/// <summary>
/// Reads <see cref="JobState"/> by name, and reads a name it does not know as
/// <see cref="JobState.FailedRecoverable"/> rather than throwing.
/// </summary>
/// <remarks>
/// <para>
/// The journal stores states as strings, which is what makes it diagnosable by
/// eye — and it is also what would make a downgrade destructive. A build that
/// predates a newly added state would throw on the unknown name, and
/// <see cref="JobStateStore.Open"/> answers a <see cref="JsonException"/> by
/// setting the whole file aside as corrupt and starting empty. That loses
/// every set's schedule anchor at once, so every set becomes due at once: a
/// version rollback would trigger a simultaneous backup of everything.
/// </para>
/// <para>
/// <see cref="JobState.FailedRecoverable"/> is the landing place because it is
/// the state the service retries on its next pass. An unrecognised terminal
/// state read as "retry" costs one redundant run; read as "complete" it could
/// silently anchor a schedule against something that never happened.
/// </para>
/// </remarks>
internal sealed class TolerantJobStateConverter : JsonConverter<JobState>
{
    public override JobState Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var numeric))
        {
            return Enum.IsDefined(typeof(JobState), numeric) ? (JobState)numeric : JobState.FailedRecoverable;
        }

        var name = reader.GetString();
        return Enum.TryParse<JobState>(name, ignoreCase: true, out var state)
            ? state
            : JobState.FailedRecoverable;
    }

    public override void Write(Utf8JsonWriter writer, JobState value, JsonSerializerOptions options)
    {
        ThrowHelper.ThrowIfNull(writer);
        writer.WriteStringValue(value.ToString());
    }
}

/// <summary>
/// A run's terminal numbers, kept on its journal row (ADR-0050). The live
/// progress stream drops them the moment a job settles — a finished job must
/// not replay as live — and for a failed or cancelled run no snapshot exists,
/// so this block is the only durable record of how far the run got. Additive:
/// a row written before it existed reads back with none.
/// </summary>
public sealed record JobRunStats
{
    /// <summary>Files the run saw — the counting tally, then the walk.</summary>
    [JsonPropertyName("files_seen")]
    public long FilesSeen { get; init; }

    /// <summary>Files captured, the reused ones included.</summary>
    [JsonPropertyName("files_done")]
    public long FilesDone { get; init; }

    /// <summary>Of the done files, how many re-emitted their prior version unchanged.</summary>
    [JsonPropertyName("files_reused")]
    public long FilesReused { get; init; }

    /// <summary>Files the run could not read; the error manifest names them.</summary>
    [JsonPropertyName("files_failed")]
    public long FilesFailed { get; init; }

    /// <summary>Logical bytes the run read.</summary>
    [JsonPropertyName("bytes_seen")]
    public long BytesSeen { get; init; }

    /// <summary>Bytes newly stored, after reuse and compression.</summary>
    [JsonPropertyName("bytes_stored")]
    public long BytesStored { get; init; }

    /// <summary>The counted plan (ADR-0048), when the run fixed one.</summary>
    [JsonPropertyName("total_files")]
    public long? TotalFiles { get; init; }

    /// <summary>The counted plan's bytes, when the run fixed one.</summary>
    [JsonPropertyName("total_bytes")]
    public long? TotalBytes { get; init; }

    /// <summary>
    /// Of the plan's bytes, how many the run had backed up (ADR-0088): all of
    /// them for a committed run, and for a failed or cancelled one how far it
    /// got. Absent from a row written before the measure existed.
    /// </summary>
    [JsonPropertyName("bytes_backed_up")]
    public long? BytesBackedUp { get; init; }

    /// <summary>
    /// Of the plan's files, how many the run had backed up (ADR-0088
    /// Amendment 1): every file it published, for a committed run, and how far
    /// it got for a failed or cancelled one. A file that failed is not among
    /// them. Absent from a row written before the measure existed.
    /// </summary>
    [JsonPropertyName("files_backed_up")]
    public long? FilesBackedUp { get; init; }
}

/// <summary>One job's durable record.</summary>
public sealed record JobRecord
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("backup_set_id")]
    public required string BackupSetId { get; init; }

    [JsonPropertyName("state")]
    public required JobState State { get; init; }

    [JsonPropertyName("started_at")]
    public required ulong StartedAt { get; init; }

    [JsonPropertyName("updated_at")]
    public required ulong UpdatedAt { get; init; }

    [JsonPropertyName("snapshot_id")]
    public string? SnapshotId { get; init; }

    [JsonPropertyName("detail")]
    public string? Detail { get; init; }

    /// <summary>
    /// The language <see cref="Detail"/> is said in, by name (ADR-0238
    /// Amendment 3), or null for a row with no detail or one kept before rows
    /// said one.
    /// </summary>
    [JsonPropertyName("detail_language")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DetailLanguage { get; init; }

    [JsonPropertyName("stats")]
    public JobRunStats? Stats { get; init; }
}

/// <summary>
/// The job-state journal (ADR-0027 §2): <c>jobs.json</c> beside
/// <c>state.json</c> — not rebuildable from the repository, but
/// deliberately <b>sacrificial</b>: resumability belongs to spool
/// checkpoints and the intent journal, never to this file. A corrupt
/// journal is set aside and restarted empty; the cost is history and one
/// coalesced catch-up run, never identity and never correctness — which
/// is exactly why it is a separate file from <c>state.json</c>, whose
/// corruption is refused loudly.
/// </summary>
public sealed class JobStateStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Converters = { new TolerantJobStateConverter(), new JsonStringEnumConverter() },
    };

    private readonly string _path;
    private readonly List<JobRecord> _jobs;

    // One journal, several writers. The scheduler transitions a job on its own
    // thread while the queue's workers transition theirs, and a connection
    // thread reads the list to answer ListJobs. Without this every one of them
    // raced: serialising the list while another thread mutated it, and — the
    // one that actually bit — two Saves whose writes landed in the opposite
    // order to the mutations they were meant to persist, so a transition that
    // had happened in memory was overwritten on disk by an older snapshot.
    private readonly Lock _gate = new();

    private JobStateStore(string path, List<JobRecord> jobs)
    {
        _path = path;
        _jobs = jobs;
    }

    /// <summary>Every recorded job, oldest first.</summary>
    /// <remarks>
    /// A snapshot, not a view: handing out the live list would let a caller
    /// enumerate it while a job transitions underneath them.
    /// </remarks>
    public IReadOnlyList<JobRecord> Jobs
    {
        get
        {
            lock (_gate)
            {
                return [.. _jobs];
            }
        }
    }

    /// <summary>Opens (or creates) the journal in <paramref name="stateDirectory"/>.</summary>
    public static JobStateStore Open(string stateDirectory)
    {
        ThrowHelper.ThrowIfNullOrWhiteSpace(stateDirectory);
        Directory.CreateDirectory(stateDirectory);
        var path = Path.Combine(stateDirectory, "jobs.json");

        if (!File.Exists(path))
        {
            return new JobStateStore(path, []);
        }

        try
        {
            // Read sharing deletion because another process may open the
            // journal while the service replaces it: `status` given a
            // repository reads it without the writer role.
            var jobs = JsonSerializer.Deserialize<List<JobRecord>>(AtomicFile.ReadAllText(path), SerializerOptions) ?? [];
            return new JobStateStore(path, jobs);
        }
        catch (JsonException)
        {
            // Sacrificial by design (ADR-0027 §2): set the wreck aside for
            // diagnosis and start empty.
            File.Move(path, path + ".corrupt", overwrite: true);
            return new JobStateStore(path, []);
        }
    }

    /// <summary>Begins a job in <see cref="JobState.Pending"/> and persists.</summary>
    public JobRecord Begin(string backupSetId, ulong nowUnixMilliseconds)
    {
        ThrowHelper.ThrowIfNullOrWhiteSpace(backupSetId);

        var job = new JobRecord
        {
            Id = Guid.NewGuid().ToString("n"),
            BackupSetId = backupSetId,
            State = JobState.Pending,
            StartedAt = nowUnixMilliseconds,
            UpdatedAt = nowUnixMilliseconds,
        };

        lock (_gate)
        {
            _jobs.Add(job);
            Save();
        }

        return job;
    }

    /// <summary>Transitions a job and persists — every transition durable and idempotent (10 §3).</summary>
    /// <param name="jobId">The job to transition.</param>
    /// <param name="state">The state it moves to.</param>
    /// <param name="nowUnixMilliseconds">When it moved.</param>
    /// <param name="detail">
    /// What to tell the operator, said under the caller's UI culture, or null
    /// to keep the detail the row has.
    /// </param>
    /// <param name="snapshotId">The snapshot the run committed, or null to keep the row's.</param>
    /// <param name="stats">How far the run got, or null to keep the row's.</param>
    /// <returns>The row on record.</returns>
    public JobRecord Transition(
        string jobId, JobState state, ulong nowUnixMilliseconds, string? detail = null, string? snapshotId = null,
        JobRunStats? stats = null)
    {
        var language = detail is null ? null : SaidLanguage.Now();
        // The lookup, the replacement and the write are one operation. Split
        // them and two transitions interleave: both read, both write, and the
        // journal keeps whichever reached the disk last rather than both.
        lock (_gate)
        {
            var index = _jobs.FindIndex(job => job.Id == jobId);
            if (index < 0)
            {
                throw new ClientStateException(Strings.FormatJobStateStore_NoJobExistsJournal(jobId));
            }

            var updated = _jobs[index] with
            {
                State = state,
                UpdatedAt = nowUnixMilliseconds,
                Detail = detail ?? _jobs[index].Detail,
                DetailLanguage = language ?? _jobs[index].DetailLanguage,
                SnapshotId = snapshotId ?? _jobs[index].SnapshotId,
                Stats = stats ?? _jobs[index].Stats,
            };

            _jobs[index] = updated;
            Save();
            return updated;
        }
    }

    /// <summary>The last COMPLETED run of a set — the schedule anchor (ADR-0027 §1).</summary>
    /// <remarks>
    /// <see cref="JobState.CompletedWithFailures"/> counts, and the reason is
    /// worth stating because the opposite reading is a live-lock. That run
    /// committed a snapshot and is genuinely the set's most recent backup;
    /// excluding it would make a set whose backup was partial look as though
    /// it had never run, so it would back up again on every scheduler pass —
    /// for ever, on a set with one permanently unreadable file.
    /// </remarks>
    public JobRecord? LastCompleted(string backupSetId)
    {
        lock (_gate)
        {
            return _jobs.LastOrDefault(job =>
                job.BackupSetId == backupSetId && IsCommitted(job.State));
        }
    }

    /// <summary>Whether a state means "a snapshot was committed by this run".</summary>
    public static bool IsCommitted(JobState state) =>
        state is JobState.Complete or JobState.CompletedWithFailures;

    /// <summary>Whether a state is terminal — the run is over, however it went.</summary>
    public static bool HasSettled(JobState state) => state is
        JobState.Complete
        or JobState.CompletedWithFailures
        or JobState.Cancelled
        or JobState.FailedRecoverable
        or JobState.FailedPermanent
        or JobState.Skipped;

    /// <summary>
    /// Settles every unfinished row and persists once — the reconciliation a
    /// starting service runs while it alone holds the writer role
    /// (ADR-0049): the journal is durable and the queue is not, so a row a
    /// dead or faulted process left mid-run would otherwise claim to be
    /// running for ever. Lands on <see cref="JobState.FailedRecoverable"/> —
    /// the state the scheduler retries (10 §3), and not
    /// <see cref="IsCommitted"/>, so no schedule anchor is invented for a
    /// backup that never finished.
    /// </summary>
    /// <param name="nowUnixMilliseconds">The stamp the settled rows carry.</param>
    /// <param name="detail">What to tell the operator on each settled row, said under the caller's UI culture.</param>
    /// <returns>The rows that were settled, empty when the journal was already honest.</returns>
    public IReadOnlyList<JobRecord> SettleUnfinished(ulong nowUnixMilliseconds, string detail)
    {
        ThrowHelper.ThrowIfNullOrWhiteSpace(detail);

        var language = SaidLanguage.Now();
        lock (_gate)
        {
            var settled = new List<JobRecord>();
            for (var index = 0; index < _jobs.Count; index++)
            {
                if (HasSettled(_jobs[index].State))
                {
                    continue;
                }

                _jobs[index] = _jobs[index] with
                {
                    State = JobState.FailedRecoverable,
                    UpdatedAt = nowUnixMilliseconds,
                    Detail = detail,
                    DetailLanguage = language,
                };
                settled.Add(_jobs[index]);
            }

            if (settled.Count > 0)
            {
                Save();
            }

            return settled;
        }
    }

    /// <summary>
    /// Whether a state is settled — the run is over, and another may begin for
    /// its set. <see cref="JobState.Paused"/> counts as settled here: a paused
    /// job holds no lane and stops nothing from running.
    /// </summary>
    public static bool IsSettled(JobState state) =>
        state is JobState.Complete or JobState.CompletedWithFailures or JobState.Cancelled
            or JobState.Paused or JobState.FailedRecoverable or JobState.FailedPermanent or JobState.Skipped;

    /// <summary>
    /// The set's most recent unsettled job, if any — the one that is queued or
    /// running right now, as far as the journal knows. A caller deciding
    /// whether to start another backup must also ask the queue whether it
    /// still holds this id: after a crash the journal can carry an unsettled
    /// row for a job no queue remembers, and that ghost must not block a set
    /// for ever.
    /// </summary>
    /// <param name="backupSetId">The set's identity.</param>
    /// <returns>The live job, or null.</returns>
    public JobRecord? LiveJobFor(string backupSetId)
    {
        ThrowHelper.ThrowIfNullOrWhiteSpace(backupSetId);

        lock (_gate)
        {
            return _jobs.LastOrDefault(job => job.BackupSetId == backupSetId && !IsSettled(job.State));
        }
    }

    /// <summary>
    /// The schedule anchor for a set, in the operator's wall-clock frame —
    /// what <see cref="Schedule.IsDue"/> and <see cref="Schedule.NextRun"/>
    /// want, or <see langword="null"/> when the set has neither completed a
    /// run nor had one skipped.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It exists to be the only place this conversion happens. The same five
    /// lines used to appear in the scheduler, the CLI and the command handler,
    /// and they were wrong in all three the same way: they built the anchor
    /// with <see cref="DateTimeOffset.FromUnixTimeMilliseconds(long)"/>, which
    /// carries offset <c>+00:00</c>, and handed it to a comparison whose other
    /// side came from <see cref="DateTimeOffset.Now"/>. Three copies of a
    /// conversion is how the same defect gets fixed twice and missed once.
    /// </para>
    /// <para>
    /// <c>ToLocalTime</c> is what makes the frame right, and it is right per
    /// instant rather than per process: it resolves the offset that was in
    /// effect when the run completed, which is exactly what a daily schedule
    /// needs on the night an offset changes.
    /// </para>
    /// </remarks>
    public DateTimeOffset? ScheduleAnchor(string backupSetId)
    {
        // A skipped run anchors as a backup does (ADR-0233 §3): the set's
        // next attempt is its next scheduled time, not the next pass.
        JobRecord? anchor;
        lock (_gate)
        {
            anchor = _jobs.LastOrDefault(job =>
                job.BackupSetId == backupSetId && (IsCommitted(job.State) || job.State == JobState.Skipped));
        }

        return anchor is not null
            ? DateTimeOffset.FromUnixTimeMilliseconds((long)anchor.UpdatedAt).ToLocalTime()
            : null;
    }

    /// <summary>Jobs the Agent retries on its next pass — recoverable failures only (10 §3).</summary>
    public IReadOnlyList<JobRecord> RecoverableFailures(string backupSetId)
    {
        lock (_gate)
        {
            return [.. _jobs.Where(job => job.BackupSetId == backupSetId && job.State == JobState.FailedRecoverable)];
        }
    }

    /// <summary>Serialises and writes the journal. Call under <c>_gate</c>.</summary>
    private void Save() =>
        AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(_jobs, SerializerOptions));
}
