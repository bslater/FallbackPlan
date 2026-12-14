using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using FallbackPlan.Replication;
using FallbackPlan.Storage.Abstractions;
using FallbackPlan.Storage.Local;

namespace FallbackPlan.PerformanceTests;

/// <summary>
/// What one replication pass costs at scale M's object count, with a 0.01 %
/// delta: the falsifier of the obligation that sync work is proportional to
/// what changed (NFR-PERF-016, ADR-0056). A source archive and
/// a destination that holds all of it but the newest run's objects are laid
/// out in memory under the namespace's own prefixes and key shapes
/// (specification 01 §2), and the copier the fan-out runs is timed over
/// them three ways: an incremental pass with the delta to carry, an
/// incremental pass with nothing to carry, and a reconciling pass, which
/// adds the catch-all sweep. The three are run twice: as a copy, and as the
/// convergence a destination with retention rules is given instead.
/// </summary>
/// <remarks>
/// <para>
/// The stores answer from memory, so the time is the pass's own processor
/// work and none of a provider's. The listings are counted, by prefix and by
/// entries, and turned into the pages a provider that answers a thousand
/// keys a page would serve, which is what a listing costs on an object
/// store. The live set is read halfway through each listing of the source's
/// data blobs, and the most of those readings reported: the destination's
/// keys for that phase are held then, and it is the largest phase.
/// </para>
/// <para>
/// Scale M is a million files over ten million versions and 5 TB. At the
/// 64 MiB a local blob seals at, that is some 80 000 data blobs; a run
/// adds a journal record, an index delta, a snapshot record, a placement
/// hint and an identity pack, and two metadata blobs, and every twentieth
/// writes a checkpoint. A thousand runs is three years of daily backups.
/// </para>
/// </remarks>
public static class SyncPassBenchmark
{
    private const int KeysAPage = 1_000;
    private const long DataBlobLength = 64L * 1024 * 1024;
    private const long MetadataBlobLength = 4L * 1024 * 1024;
    private const long RecordLength = 4L * 1024;

    /// <summary>Runs the measurement and prints it.</summary>
    /// <param name="dataBlobs">The archive's data blobs.</param>
    /// <param name="runs">The runs that wrote it.</param>
    /// <param name="deltaPercent">How much of the archive the newest run added, in percent of its objects.</param>
    /// <returns>The process exit code.</returns>
    public static async Task<int> RunAsync(int dataBlobs, int runs, double deltaPercent)
    {
        var random = new Random(20261214);
        var source = new MeasuredObjectStore();
        var destination = new MeasuredObjectStore();

        var writer = new Writer(Opaque(random, 16), Opaque(random, 16), Opaque(random, 16));
        var archive = Layout(random, writer, dataBlobs, runs);
        var deltaBlobs = Math.Max(1, (int)Math.Round(archive.Count * deltaPercent / 100.0));
        var delta = NewestRun(random, writer, runs, deltaBlobs);

        foreach (var (key, length) in archive)
        {
            source.Seed(key, length);
            destination.Seed(key, length);
        }

        foreach (var (key, length) in delta)
        {
            source.Seed(key, length);
        }

        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"sync-pass: {source.Count:N0} objects at the source ({dataBlobs:N0} data blobs over {runs:N0} runs), "
            + $"{delta.Count:N0} of them the destination lacks ({delta.Count * 100.0 / source.Count:F3} % of the archive)"));

        await MeasureAsync("incremental pass, the delta to carry", source, destination, CopyScope.Incremental, keeps: null);
        await MeasureAsync("incremental pass, nothing to carry", source, destination, CopyScope.Incremental, keeps: null);
        await MeasureAsync("reconciling pass, nothing to carry", source, destination, CopyScope.Reconcile, keeps: null);

        // A destination with retention rules is converged rather than copied
        // to, every pass with work: the same push, then a drop half. A
        // keep-set that keeps everything drops nothing and lists as any
        // other does.
        foreach (var (key, _) in delta)
        {
            destination.Remove(key);
        }

        static bool KeepsEverything(string key) => true;
        await MeasureAsync("converging incremental pass, the delta to carry", source, destination, CopyScope.Incremental, KeepsEverything);
        await MeasureAsync("converging incremental pass, nothing to carry", source, destination, CopyScope.Incremental, KeepsEverything);
        await MeasureAsync("converging reconciling pass, nothing to carry", source, destination, CopyScope.Reconcile, KeepsEverything);
        return 0;
    }

    /// <summary>
    /// Runs the same passes between two local stores, whose objects are
    /// empty files laid out under the same keys, and prints what each holds
    /// while it lists: a local store answers a listing by walking its
    /// folders, so what it holds is the store's own and not the pass's.
    /// </summary>
    /// <param name="dataBlobs">The archive's data blobs.</param>
    /// <param name="runs">The runs that wrote it.</param>
    /// <param name="deltaPercent">How much of the archive the newest run added, in percent of its objects.</param>
    /// <returns>The process exit code.</returns>
    public static async Task<int> RunAtLocalStoresAsync(int dataBlobs, int runs, double deltaPercent)
    {
        var random = new Random(20261214);
        var writer = new Writer(Opaque(random, 16), Opaque(random, 16), Opaque(random, 16));
        var archive = Layout(random, writer, dataBlobs, runs);
        var deltaBlobs = Math.Max(1, (int)Math.Round(archive.Count * deltaPercent / 100.0));
        var delta = NewestRun(random, writer, runs, deltaBlobs);

        var under = Path.Combine(Path.GetTempPath(), "fbp-sync-pass-local", Guid.NewGuid().ToString("n"));
        var sourceRoot = Path.Combine(under, "source");
        var destinationRoot = Path.Combine(under, "destination");
        try
        {
            var laying = Stopwatch.StartNew();
            foreach (var (key, _) in archive)
            {
                Lay(sourceRoot, key);
                Lay(destinationRoot, key);
            }

            foreach (var (key, _) in delta)
            {
                Lay(sourceRoot, key);
            }

            laying.Stop();
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"sync-pass-local: {archive.Count + delta.Count:N0} objects at the source ({dataBlobs:N0} data blobs over {runs:N0} runs), "
                + $"{delta.Count:N0} of them the destination lacks; laid out as empty files in {laying.Elapsed.TotalSeconds:F1} s"));

            var source = new ObservedStore(new LocalFileSystemObjectStore(sourceRoot));
            var destination = new ObservedStore(new LocalFileSystemObjectStore(destinationRoot));

            await MeasureListingAsync("a listing of the source's data blobs", source, "blobs/data/");
            await MeasureListingAsync("a listing of the source's whole namespace", source, string.Empty);

            // Each pass is run twice, timed and then read: a reading forces a
            // full collection, whose cost grows with what is live. A pass with
            // the delta to carry has it taken from the destination again first.
            async Task WithoutTheDelta()
            {
                foreach (var (key, _) in delta)
                {
                    await destination.DeleteAsync(ObjectKey.Parse(key), DeleteConditions.None, CancellationToken.None);
                }
            }

            static Task AsItStands() => Task.CompletedTask;
            static bool KeepsEverything(string key) => true;
            await MeasureLocalPassAsync("incremental copy, the delta to carry", source, destination, CopyScope.Incremental, null, WithoutTheDelta);
            await MeasureLocalPassAsync("incremental copy, nothing to carry", source, destination, CopyScope.Incremental, null, AsItStands);
            await MeasureLocalPassAsync("reconciling copy, nothing to carry", source, destination, CopyScope.Reconcile, null, AsItStands);
            await MeasureLocalPassAsync("converging incremental pass, the delta to carry", source, destination, CopyScope.Incremental, KeepsEverything, WithoutTheDelta);
            await MeasureLocalPassAsync("converging incremental pass, nothing to carry", source, destination, CopyScope.Incremental, KeepsEverything, AsItStands);
            await MeasureLocalPassAsync("converging reconciling pass, nothing to carry", source, destination, CopyScope.Reconcile, KeepsEverything, AsItStands);
            return 0;
        }
        finally
        {
            if (Directory.Exists(under))
            {
                Directory.Delete(under, recursive: true);
            }
        }
    }

    private static void Lay(string root, string key)
    {
        var path = Path.Combine(root, key.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Create(path).Dispose();
    }

    /// <summary>
    /// One listing timed to its first entry and its last, and then read again
    /// with the live set read every <see cref="LiveReadingEvery"/> entries and
    /// the most kept.
    /// </summary>
    /// <remarks>
    /// Each reading of the listing is a method of its own: a listing's state
    /// is held by the method that reads it until that method returns, and a
    /// baseline taken while the timed listing's state is still reachable would
    /// hide what the read listing holds.
    /// </remarks>
    private static async Task MeasureListingAsync(string label, ObservedStore store, string prefix)
    {
        var parsed = prefix.Length == 0 ? ObjectPrefix.All : ObjectPrefix.Parse(prefix);
        var (entries, first, last) = await TimeListingAsync(store, parsed);
        var (live, allocated) = await ReadListingAsync(store, parsed);

        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"  {label}: {entries:N0} entries in {last.TotalSeconds:F3} s, the first after {first.TotalSeconds:F3} s"));
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"    live set while it lists: {live}; allocated {allocated / 1048576.0:F1} MiB, {allocated / (double)Math.Max(1, entries):F0} B an entry"));
    }

    private static async Task<(long Entries, TimeSpan First, TimeSpan Last)> TimeListingAsync(ObservedStore store, ObjectPrefix prefix)
    {
        var clock = Stopwatch.StartNew();
        TimeSpan? first = null;
        long entries = 0;
        await foreach (var _ in store.ListAsync(prefix, ListOptions.Default, CancellationToken.None))
        {
            first ??= clock.Elapsed;
            entries++;
        }

        return (entries, first ?? TimeSpan.Zero, clock.Elapsed);
    }

    private static async Task<(string Live, long Allocated)> ReadListingAsync(ObservedStore store, ObjectPrefix prefix)
    {
        var baseline = GC.GetTotalMemory(forceFullCollection: true);
        long? live = null;
        store.OnYield = (_, ordinal) => live = Reading(live, ordinal);
        var allocated = GC.GetTotalAllocatedBytes(precise: true);
        await foreach (var _ in store.ListAsync(prefix, ListOptions.Default, CancellationToken.None))
        {
        }

        allocated = GC.GetTotalAllocatedBytes(precise: true) - allocated;
        store.OnYield = null;
        return (Held(live, baseline), allocated);
    }

    private static async Task MeasureLocalPassAsync(
        string label,
        ObservedStore source,
        ObservedStore destination,
        CopyScope scope,
        Func<string, bool>? keeps,
        Func<Task> prepare)
    {
        await prepare();
        source.Reset();
        destination.Reset();
        var (elapsed, allocated, copied, alreadyHeld) = await TimeLocalPassAsync(source, destination, scope, keeps);
        var sourceListed = source.EntriesListed;
        var destinationListed = destination.EntriesListed;
        var sourceListings = source.Listings;
        var destinationListings = destination.Listings;

        await prepare();
        var live = await ReadLocalPassAsync(source, destination, scope, keeps);

        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"  {label}: {elapsed.TotalSeconds:F3} s; copied {copied:N0}, already held {alreadyHeld:N0}"));
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"    entries listed: source {sourceListed:N0} in {sourceListings} listings, destination {destinationListed:N0} in {destinationListings}"));
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"    live set while the source lists: {live}; allocated {allocated / 1048576.0:F1} MiB, "
            + $"{allocated / (double)Math.Max(1, sourceListed + destinationListed):F0} B an entry listed"));
    }

    private static async Task<(TimeSpan Elapsed, long Allocated, long Copied, long AlreadyHeld)> TimeLocalPassAsync(
        ObservedStore source, ObservedStore destination, CopyScope scope, Func<string, bool>? keeps)
    {
        var allocated = GC.GetTotalAllocatedBytes(precise: true);
        var clock = Stopwatch.StartNew();
        var (copied, alreadyHeld) = await PassAsync(source, destination, scope, keeps);
        clock.Stop();
        return (clock.Elapsed, GC.GetTotalAllocatedBytes(precise: true) - allocated, copied, alreadyHeld);
    }

    private static async Task<string> ReadLocalPassAsync(
        ObservedStore source, ObservedStore destination, CopyScope scope, Func<string, bool>? keeps)
    {
        var baseline = GC.GetTotalMemory(forceFullCollection: true);
        long? live = null;
        source.OnYield = (_, ordinal) => live = Reading(live, ordinal);
        await PassAsync(source, destination, scope, keeps);
        source.OnYield = null;
        return Held(live, baseline);
    }

    private static async Task<(long Copied, long AlreadyHeld)> PassAsync(
        ObservedStore source, ObservedStore destination, CopyScope scope, Func<string, bool>? keeps)
    {
        if (keeps is null)
        {
            var outcome = await StoreToStoreCopier.CopyAsync(source, destination, CancellationToken.None, scope: scope);
            return (outcome.Copied, outcome.AlreadyHeld);
        }

        var converged = await StoreToStoreCopier.ConvergeAsync(source, destination, keeps, CancellationToken.None, scope: scope);
        return (converged.Copied, converged.AlreadyHeld);
    }

    private const int LiveReadingEvery = 20_000;

    private static long? Reading(long? most, long ordinal)
    {
        if (ordinal % LiveReadingEvery != 0)
        {
            return most;
        }

        var reading = GC.GetTotalMemory(forceFullCollection: true);
        return most is { } held ? Math.Max(held, reading) : reading;
    }

    private static string Held(long? live, long baseline) =>
        live is { } held ? string.Create(CultureInfo.InvariantCulture, $"{(held - baseline) / 1048576.0:F1} MiB at most") : "not reached";

    private static async Task MeasureAsync(
        string label,
        MeasuredObjectStore source,
        MeasuredObjectStore destination,
        CopyScope scope,
        Func<string, bool>? keeps)
    {
        source.Reset();
        destination.Reset();

        // Read halfway through each listing of the source's data blobs, and
        // the most kept: the destination's keys for that phase are held by
        // then, and in a convergence's drop half the source's half-gathered
        // keys beside them.
        var dataBlobsAtSource = source.CountUnder("blobs/data/");
        long? live = null;
        source.OnYield = (key, ordinal) =>
        {
            if (key.StartsWith("blobs/data/", StringComparison.Ordinal) && ordinal == dataBlobsAtSource / 2)
            {
                var reading = GC.GetTotalMemory(forceFullCollection: true);
                live = live is { } most ? Math.Max(most, reading) : reading;
            }
        };

        var baseline = GC.GetTotalMemory(forceFullCollection: true);
        var allocated = GC.GetTotalAllocatedBytes(precise: true);
        var clock = Stopwatch.StartNew();
        var (copied, alreadyHeld) = keeps is null
            ? await CopyAsync(source, destination, scope)
            : await ConvergeAsync(source, destination, keeps, scope);
        clock.Stop();
        allocated = GC.GetTotalAllocatedBytes(precise: true) - allocated;
        source.OnYield = null;

        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"  {label}: {clock.Elapsed.TotalSeconds:F3} s; copied {copied:N0}, already held {alreadyHeld:N0}"));
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"    listings: source {source.Listings.Count} ({Prefixes(source)}), destination {destination.Listings.Count} ({Prefixes(destination)})"));
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"    entries listed: source {source.EntriesListed:N0}, destination {destination.EntriesListed:N0}; "
            + $"pages at {KeysAPage:N0} keys a page: source {source.Pages:N0}, destination {destination.Pages:N0}"));
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"    requests besides listings: source {source.MetadataReads:N0} metadata, {source.Reads:N0} reads; "
            + $"destination {destination.MetadataReads:N0} metadata, {destination.Puts:N0} puts, {destination.Deletes:N0} deletes"));
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"    live set while the data blobs are listed: {(live is { } held ? $"{(held - baseline) / 1048576.0:F1} MiB over the stores' own" : "not reached")}; "
            + $"allocated over the pass: {allocated / 1048576.0:F1} MiB, {allocated / (double)Math.Max(1, source.EntriesListed + destination.EntriesListed):F0} B an entry listed"));
    }

    private static async Task<(long Copied, long Held)> CopyAsync(
        MeasuredObjectStore source, MeasuredObjectStore destination, CopyScope scope)
    {
        var outcome = await StoreToStoreCopier.CopyAsync(source, destination, CancellationToken.None, scope: scope);
        return (outcome.Copied, outcome.AlreadyHeld);
    }

    private static async Task<(long Copied, long Held)> ConvergeAsync(
        MeasuredObjectStore source, MeasuredObjectStore destination, Func<string, bool> keeps, CopyScope scope)
    {
        var outcome = await StoreToStoreCopier.ConvergeAsync(source, destination, keeps, CancellationToken.None, scope: scope);
        return (outcome.Copied, outcome.AlreadyHeld);
    }

    private static string Prefixes(MeasuredObjectStore store) =>
        string.Join(", ", store.Listings.Select(listing => listing switch
        {
            { Prefix.Length: 0, ResumeAfter: null } => "everything",
            { Prefix.Length: 0 } => "everything after " + listing.ResumeAfter,
            { ResumeAfter: null } => listing.Prefix,
            _ => listing.Prefix + " after " + listing.ResumeAfter,
        }));

    /// <summary>The archive as <paramref name="runs"/> runs wrote it, keyed as specification 01 §2 keys it.</summary>
    private static List<(string Key, long Length)> Layout(Random random, Writer writer, int dataBlobs, int runs)
    {
        var objects = new List<(string, long)> { ("repository-format", RecordLength) };

        for (var blob = 0; blob < dataBlobs; blob++)
        {
            objects.Add((BlobKey(random, "data"), DataBlobLength));
        }

        for (var run = 0; run < runs; run++)
        {
            objects.Add((BlobKey(random, "meta"), MetadataBlobLength));
            objects.Add((BlobKey(random, "meta"), MetadataBlobLength));
            objects.AddRange(RunRecords(random, writer, run));
            if (run % 20 == 19)
            {
                objects.Add(($"index/checkpoint/{Decimal(run)}/{Opaque(random, 16)}", MetadataBlobLength));
            }
        }

        for (var month = 0; month < 12; month++)
        {
            objects.Add(($"audit/{Decimal(month)}/{Opaque(random, 16)}", RecordLength));
        }

        return objects;
    }

    /// <summary>The objects a run after the archive's last adds: its data blobs, a metadata blob and its records.</summary>
    private static List<(string Key, long Length)> NewestRun(Random random, Writer writer, int runs, int dataBlobs)
    {
        var objects = new List<(string, long)>();
        for (var blob = 0; blob < dataBlobs; blob++)
        {
            objects.Add((BlobKey(random, "data"), DataBlobLength));
        }

        objects.Add((BlobKey(random, "meta"), MetadataBlobLength));
        objects.AddRange(RunRecords(random, writer, runs));
        return objects;
    }

    private static IEnumerable<(string Key, long Length)> RunRecords(Random random, Writer writer, int run)
    {
        var snapshot = Opaque(random, 16);
        yield return ($"journal/{writer.Id}/{Decimal(run)}", RecordLength);
        yield return ($"index/delta/{Decimal(run)}/{Opaque(random, 16)}", MetadataBlobLength);
        yield return ($"hints/placement/{snapshot}", RecordLength);
        yield return ($"hints/identity-pack/{writer.Device}/{Decimal(run)}/{snapshot}/{Decimal(0)}", MetadataBlobLength);
        yield return ($"snapshots/{writer.Device}/{writer.Set}/{snapshot}", RecordLength);
    }

    /// <summary>A store blob key under its shard: the first four characters of its keyed rendering (01 §2).</summary>
    private static string BlobKey(Random random, string kind)
    {
        var rendered = Opaque(random, 32);
        return $"blobs/{kind}/{rendered[..4]}/{rendered}";
    }

    private static string Decimal(int value) => value.ToString("D16", CultureInfo.InvariantCulture);

    /// <summary>Random bytes rendered as lowercase unpadded base32, as the namespace renders an opaque identifier.</summary>
    private static string Opaque(Random random, int bytes)
    {
        const string Alphabet = "abcdefghijklmnopqrstuvwxyz234567";
        Span<byte> value = stackalloc byte[bytes];
        random.NextBytes(value);
        var rendered = new char[(bytes * 8 + 4) / 5];
        var buffer = 0;
        var bits = 0;
        var at = 0;
        foreach (var b in value)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                rendered[at++] = Alphabet[(buffer >> (bits - 5)) & 31];
                bits -= 5;
            }
        }

        if (bits > 0)
        {
            rendered[at] = Alphabet[(buffer << (5 - bits)) & 31];
        }

        return new string(rendered);
    }

    /// <summary>The device, set and writer whose runs wrote the archive, as the keys name them.</summary>
    private sealed record Writer(string Device, string Set, string Id);

    /// <summary>
    /// A store held in memory, listing in ordinal key order as every provider
    /// must, that counts what it is asked: each listing and the entries it
    /// gave, and every other request.
    /// </summary>
    private sealed class MeasuredObjectStore : IObjectStore
    {
        private static readonly byte[] Content = new byte[16];

        private readonly SortedSet<string> _keys = new(StringComparer.Ordinal);
        private readonly Dictionary<string, long> _lengths = new(StringComparer.Ordinal);
        private readonly List<(string Prefix, string? ResumeAfter, long Entries)> _listings = [];

        public Action<string, long>? OnYield { get; set; }

        public int Count => _keys.Count;

        public List<(string Prefix, string? ResumeAfter, long Entries)> Listings => _listings;

        public long EntriesListed => _listings.Sum(listing => listing.Entries);

        public long MetadataReads { get; private set; }

        public long Reads { get; private set; }

        public long Puts { get; private set; }

        public long Deletes { get; private set; }

        public StoreCapabilities Capabilities { get; } = new() { ConditionalCreate = true };

        public void Seed(string key, long length)
        {
            _keys.Add(key);
            _lengths[key] = length;
        }

        public void Remove(string key)
        {
            _keys.Remove(key);
            _lengths.Remove(key);
        }

        public int CountUnder(string prefix) => Under(prefix).Count;

        /// <summary>The pages the listings were served in: a request each.</summary>
        public long Pages { get; private set; }

        public void Reset()
        {
            _listings.Clear();
            MetadataReads = 0;
            Reads = 0;
            Puts = 0;
            Deletes = 0;
            Pages = 0;
        }

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken)
        {
            MetadataReads++;
            return ValueTask.FromResult(_lengths.TryGetValue(key.Value, out var length)
                ? new GetMetadataResult(new ObjectMetadata(length, LastModified: null))
                : GetMetadataResult.NotFound);
        }

        public ValueTask<OpenReadResult> OpenReadAsync(
            ObjectKey key, ObjectRange? range, CancellationToken cancellationToken)
        {
            Reads++;
            return ValueTask.FromResult(_lengths.ContainsKey(key.Value)
                ? new OpenReadResult(new MemoryStream(Content, writable: false))
                : OpenReadResult.NotFound);
        }

        public async ValueTask<PutResult> PutAsync(
            ObjectKey key,
            Func<CancellationToken, ValueTask<Stream>> openContent,
            PutConditions conditions,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(openContent);
            ArgumentNullException.ThrowIfNull(conditions);
            Puts++;
            if (conditions.CreateIfAbsent && _lengths.ContainsKey(key.Value))
            {
                return new PutResult(PutOutcome.AlreadyExists);
            }

            await using var content = await openContent(cancellationToken).ConfigureAwait(false);
            await content.CopyToAsync(Stream.Null, cancellationToken).ConfigureAwait(false);
            Seed(key.Value, Content.Length);
            return new PutResult(PutOutcome.Created);
        }

        /// <remarks>
        /// Served a page at a time, each read from the key the last ended at,
        /// as a provider serves one: what is written or deleted while a
        /// listing is open is seen or not by the pages still to come, and
        /// does not end it.
        /// </remarks>
        public async IAsyncEnumerable<ObjectEntry> ListAsync(
            ObjectPrefix prefix,
            ListOptions options,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(options);
            var listing = _listings.Count;
            _listings.Add((prefix.Value, options.ResumeAfter, 0));
            long yielded = 0;
            var after = options.ResumeAfter;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Pages++;
                var page = new List<string>(KeysAPage + 1);
                foreach (var key in From(prefix.Value, after))
                {
                    page.Add(key);
                    if (page.Count > KeysAPage)
                    {
                        break;
                    }
                }

                var more = page.Count > KeysAPage;
                foreach (var key in page.Take(KeysAPage))
                {
                    if (!_lengths.TryGetValue(key, out var length))
                    {
                        continue;
                    }

                    yielded++;
                    _listings[listing] = (prefix.Value, options.ResumeAfter, yielded);
                    OnYield?.Invoke(key, yielded);

                    // A key of its own, as a provider's listing decodes one, so
                    // what the pass keeps of a listing is counted as it would be.
                    var listed = new string(key.AsSpan());
                    yield return new ObjectEntry(ObjectKey.Parse(listed), length, listed);
                }

                if (!more)
                {
                    break;
                }

                after = page[KeysAPage - 1];
            }

            await Task.CompletedTask.ConfigureAwait(false);
        }

        public ValueTask<DeleteResult> DeleteAsync(
            ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken)
        {
            Deletes++;
            var removed = _lengths.Remove(key.Value) && _keys.Remove(key.Value);
            return ValueTask.FromResult(new DeleteResult(removed ? DeleteOutcome.Deleted : DeleteOutcome.NotFound));
        }

        private SortedSet<string> Under(string prefix) =>
            prefix.Length == 0 ? _keys : _keys.GetViewBetween(prefix, prefix + char.MaxValue);

        /// <summary>The keys under a prefix after one, in order, from a view the next page reads afresh.</summary>
        /// <remarks>A view's bounds are read and never its count, which walks every key it holds.</remarks>
        private IEnumerable<string> From(string prefix, string? after)
        {
            var under = Under(prefix);
            if (after is null)
            {
                return under;
            }

            if (under.Max is not { } upper || string.CompareOrdinal(after, upper) >= 0)
            {
                return [];
            }

            return string.CompareOrdinal(after, under.Min) < 0
                ? under
                : under.GetViewBetween(after, upper).Where(key => string.CompareOrdinal(key, after) > 0);
        }
    }

    /// <summary>A store passed through, its listings counted and each entry it gives told as it is given.</summary>
    private sealed class ObservedStore(IObjectStore inner) : IObjectStore
    {
        public Action<string, long>? OnYield { get; set; }

        public int Listings { get; private set; }

        public long EntriesListed { get; private set; }

        public StoreCapabilities Capabilities => inner.Capabilities;

        public void Reset()
        {
            Listings = 0;
            EntriesListed = 0;
        }

        public ValueTask<GetMetadataResult> GetMetadataAsync(ObjectKey key, CancellationToken cancellationToken) =>
            inner.GetMetadataAsync(key, cancellationToken);

        public ValueTask<OpenReadResult> OpenReadAsync(ObjectKey key, ObjectRange? range, CancellationToken cancellationToken) =>
            inner.OpenReadAsync(key, range, cancellationToken);

        public ValueTask<PutResult> PutAsync(
            ObjectKey key,
            Func<CancellationToken, ValueTask<Stream>> openContent,
            PutConditions conditions,
            CancellationToken cancellationToken) =>
            inner.PutAsync(key, openContent, conditions, cancellationToken);

        public async IAsyncEnumerable<ObjectEntry> ListAsync(
            ObjectPrefix prefix,
            ListOptions options,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Listings++;
            long yielded = 0;
            await foreach (var entry in inner.ListAsync(prefix, options, cancellationToken).ConfigureAwait(false))
            {
                yielded++;
                EntriesListed++;
                OnYield?.Invoke(entry.Key.Value, yielded);
                yield return entry;
            }
        }

        public ValueTask<DeleteResult> DeleteAsync(ObjectKey key, DeleteConditions conditions, CancellationToken cancellationToken) =>
            inner.DeleteAsync(key, conditions, cancellationToken);
    }
}
