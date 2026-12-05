using System.Collections.Concurrent;
using System.IO;
using System.Windows.Threading;
using Blackglass.Trace.Core;

namespace Blackglass.Trace;

/// <summary>One log file inside a tab.</summary>
internal sealed class LogSource(int id, string path)
{
    private volatile bool _visible = true;

    public int Id { get; } = id;

    public string Path { get; } = path;

    /// <summary>The file name, in the capitals it has on disk once the file has been opened.</summary>
    public string Name { get; set; } = System.IO.Path.GetFileName(path);

    /// <summary>Whether the file's entries are included in the tab's view.</summary>
    public bool Visible
    {
        get => _visible;
        set => _visible = value;
    }

    /// <summary>The open file, once the background worker has opened it.</summary>
    public LogFile? File { get; set; }

    /// <summary>Why the file could not be opened, if it could not.</summary>
    public string? Error { get; set; }

    public bool Structured { get; set; }

    // Everything below belongs to the background worker.
    public int Generation { get; set; }

    public int StructureSampled { get; set; }

    public long LastTime { get; set; }

    /// <summary>The time of each entry, never going backwards, so files can be merged in order.</summary>
    public ChunkedList<long> Times { get; set; } = new();

    public ChunkedList<byte> Severities { get; set; } = new();

    public ChunkedList<int> Matches { get; set; } = new();

    public int ScannedTo { get; set; }

    public int MergedTo { get; set; }

    public void ResetProgress()
    {
        Times = new ChunkedList<long>();
        Severities = new ChunkedList<byte>();
        LastTime = 0;
        ResetMatches();
    }

    public void ResetMatches()
    {
        Matches = new ChunkedList<int>();
        ScannedTo = 0;
        MergedTo = 0;
    }
}

/// <summary>Which entry each row of the grid shows.</summary>
internal sealed class ViewMap
{
    /// <summary>Changes whenever rows already shown may have moved.</summary>
    public int Id { get; init; }

    public required LogSource[] Sources { get; init; }

    /// <summary>The only visible source, when the view is not a merge.</summary>
    public int Single { get; init; } = -1;

    public ChunkedList<int>? Matches { get; init; }

    public int MatchCount { get; init; }

    public int[] Tail { get; init; } = [];

    /// <summary>For a merged view: the source and entry of each row, packed together.</summary>
    public ChunkedList<long>? Order { get; init; }

    /// <summary>How many rows of <see cref="Order"/> this view uses. The list itself keeps growing.</summary>
    public int OrderCount { get; init; }

    /// <summary>For a merged view: entries still being written, shown after the merged rows.</summary>
    public long[] OrderTail { get; init; } = [];

    public int Count { get; init; }

    public static long Pack(int source, int entry) => ((long)source << 32) | (uint)entry;

    public (LogSource Source, int Entry) Resolve(int viewIndex)
    {
        if (Order is not null)
        {
            long packed = viewIndex < OrderCount ? Order[viewIndex] : OrderTail[viewIndex - OrderCount];
            return (Sources[(int)(packed >> 32)], (int)(packed & 0xFFFFFFFF));
        }

        LogSource source = Sources[Single];
        if (Matches is null)
        {
            return (source, viewIndex);
        }

        return (source, viewIndex < MatchCount ? Matches[viewIndex] : Tail[viewIndex - MatchCount]);
    }

    /// <summary>Finds the row showing an entry, or -1 if it is not in the view.</summary>
    public int IndexOf(LogSource source, int entry)
    {
        if (Order is not null)
        {
            int sourceIndex = Array.IndexOf(Sources, source);
            if (sourceIndex < 0)
            {
                return -1;
            }

            long packed = Pack(sourceIndex, entry);
            for (int i = 0; i < OrderCount; i++)
            {
                if (Order[i] == packed)
                {
                    return i;
                }
            }

            int tailIndex = Array.IndexOf(OrderTail, packed);
            return tailIndex < 0 ? -1 : OrderCount + tailIndex;
        }

        if (Single < 0 || !ReferenceEquals(Sources[Single], source))
        {
            return -1;
        }

        if (Matches is null)
        {
            return entry < Count ? entry : -1;
        }

        int low = 0;
        int high = MatchCount - 1;
        while (low <= high)
        {
            int mid = low + ((high - low) / 2);
            int value = Matches[mid];
            if (value == entry)
            {
                return mid;
            }

            if (value < entry)
            {
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        int tail = Array.IndexOf(Tail, entry);
        return tail < 0 ? -1 : MatchCount + tail;
    }
}

/// <summary>What a tab should currently show, produced by its background worker.</summary>
internal sealed record ViewSnapshot(
    ViewMap Map,
    int Total,
    bool Filtered,
    bool Scanning,
    bool Provisional,
    bool Structured,
    byte[] Strip)
{
    public LogSource[] Sources => Map.Sources;

    public int Count => Map.Count;
}

/// <summary>
/// The contents of one tab and the background work that goes with it: opening and indexing its
/// files, watching them for new entries, merging them by time and filtering. None of it runs on
/// the UI thread, so typing a filter or opening a huge file never makes the window stutter.
/// </summary>
internal sealed class LogDocument : IDisposable
{
    public const int StripBuckets = 256;

    private const int SummaryBatch = 250_000;
    private const int FilterBatch = 50_000;
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(400);

    private readonly Dispatcher _dispatcher;
    private readonly Action<LogDocument, ViewSnapshot> _onView;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _wake = new(0);
    private readonly ConcurrentQueue<Action> _commands = new();
    private readonly List<LogSource> _sources = [];
    private int _nextSourceId;

    // Worker state.
    private LogFilter _filter = LogFilter.Empty;
    private int _filterId;
    private string _mapKey = string.Empty;
    private int _mapId;
    private ChunkedList<long>? _order;
    private long _lastMergedTime;
    private ViewSnapshot? _last;
    private byte[] _strip = [];
    private (int MapId, int Count, long Summarised) _stripFor = (-1, -1, -1);

    public LogDocument(Dispatcher dispatcher, Action<LogDocument, ViewSnapshot> onView)
    {
        _dispatcher = dispatcher;
        _onView = onView;
        _ = Task.Run(RunAsync);
    }

    /// <summary>Adds a file to the tab. Returns the existing source if it is already there.</summary>
    public LogSource? AddSource(string path, IReadOnlyCollection<LogSource> existing)
    {
        if (existing.Any(s => string.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var source = new LogSource(Interlocked.Increment(ref _nextSourceId), path);
        Post(() => _sources.Add(source));
        return source;
    }

    public void RemoveSource(LogSource source) => Post(() =>
    {
        if (_sources.Remove(source))
        {
            source.File?.Dispose();
            source.File = null;
        }
    });

    public void SetVisible(LogSource source, bool visible) => Post(() => source.Visible = visible);

    public void SetFilter(LogFilter filter) => Post(() =>
    {
        if (!filter.SameAs(_filter))
        {
            _filter = filter;
            _filterId++;
            foreach (LogSource source in _sources)
            {
                source.ResetMatches();
            }
        }
    });

    public void Dispose()
    {
        _stop.Cancel();
        _wake.Release();
    }

    /// <summary>
    /// Looks for the next or previous row containing <paramref name="text"/>, starting after
    /// <paramref name="from"/> and wrapping round. Returns -1 if nothing matches.
    /// </summary>
    public static int Find(ViewSnapshot view, string text, int from, bool forward, CancellationToken cancellation)
    {
        int count = view.Count;
        if (count == 0 || text.Length == 0)
        {
            return -1;
        }

        LogFilter filter = LogFilter.Containing(text);
        ViewMap map = view.Map;
        const int Chunk = 20_000;

        // Search the rows after (or before) the start first, then wrap round to the rest.
        (int Start, int End)[] ranges = forward
            ? [(from + 1, count), (0, Math.Min(from + 1, count))]
            : [(0, Math.Max(from, 0)), (Math.Max(from, 0), count)];

        foreach ((int rangeStart, int rangeEnd) in ranges)
        {
            for (int done = 0; done < rangeEnd - rangeStart; done += Chunk)
            {
                cancellation.ThrowIfCancellationRequested();
                int a = forward ? rangeStart + done : Math.Max(rangeStart, rangeEnd - done - Chunk);
                int b = forward ? Math.Min(rangeEnd, a + Chunk) : rangeEnd - done;
                int found = -1;

                if (map.Order is null && map.Matches is null)
                {
                    // Rows are entries, so a whole block can be searched in one pass over the file.
                    map.Sources[map.Single].File?.FindMatches(filter, a, b, i =>
                    {
                        if (forward ? found < 0 : true)
                        {
                            found = i;
                        }
                    });
                }
                else
                {
                    for (int i = forward ? a : b - 1; forward ? i < b : i >= a; i += forward ? 1 : -1)
                    {
                        (LogSource source, int entry) = map.Resolve(i);
                        if (source.File?.IsMatch(filter, entry) == true)
                        {
                            found = i;
                            break;
                        }
                    }
                }

                if (found >= 0)
                {
                    return found;
                }
            }
        }

        return -1;
    }

    private void Post(Action command)
    {
        _commands.Enqueue(command);
        _wake.Release();
    }

    private async Task RunAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                while (_commands.TryDequeue(out Action? command))
                {
                    command();
                }

                bool moreWork = false;
                foreach (LogSource source in _sources)
                {
                    try
                    {
                        moreWork |= Advance(source);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // A network blip or a locked file: try again on the next pass.
                    }
                }

                Publish(BuildView());

                if (!moreWork && _commands.IsEmpty)
                {
                    try
                    {
                        await _wake.WaitAsync(PollInterval, _stop.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
        }
        finally
        {
            foreach (LogSource source in _sources)
            {
                source.File?.Dispose();
            }
        }
    }

    /// <summary>Does one slice of work on a file. Returns true if there is more to do straight away.</summary>
    private bool Advance(LogSource source)
    {
        if (source.File is null)
        {
            if (source.Error is not null)
            {
                return false;
            }

            try
            {
                source.File = LogFile.Open(source.Path);
                source.Generation = source.File.Generation;
                source.Name = NameOnDisk(source.Path) ?? source.Name;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or System.Security.SecurityException)
            {
                source.Error = ex.Message;
                return false;
            }
        }

        LogFile file = source.File;
        file.Refresh();

        if (source.Generation != file.Generation)
        {
            // The file was truncated or replaced, so everything learned about it is out of date.
            source.Generation = file.Generation;
            source.ResetProgress();
            source.Structured = false;
            source.StructureSampled = 0;
            _mapKey = string.Empty;
        }

        int stable = file.StableCount;
        int total = file.Count;

        if (!source.Structured && source.StructureSampled < 200 && total > source.StructureSampled)
        {
            int end = Math.Min(total, 200);
            for (int i = source.StructureSampled; i < end && !source.Structured; i++)
            {
                source.Structured = file.GetEntry(i).Format != LogEntryFormat.Plain;
            }

            source.StructureSampled = end;
        }

        bool more = false;
        if (source.Times.Count < stable)
        {
            int end = Math.Min(stable, source.Times.Count + SummaryBatch);
            file.ReadSummaries(source.Times.Count, end, (_, ticks, severity) =>
            {
                long time = Math.Max(ticks, source.LastTime);
                source.LastTime = time;
                source.Times.Add(time);
                source.Severities.Add((byte)severity);
            });
            more |= source.Times.Count < stable;
        }

        if (!_filter.IsEmpty && source.ScannedTo < stable)
        {
            int end = Math.Min(stable, source.ScannedTo + FilterBatch);
            file.FindMatches(_filter, source.ScannedTo, end, source.Matches.Add);
            source.ScannedTo = end;
            more |= end < stable;
        }

        return more;
    }

    /// <summary>A path typed or passed in lower case still shows the name as it is on disk.</summary>
    private static string? NameOnDisk(string path)
    {
        try
        {
            string? folder = Path.GetDirectoryName(path);
            string[] found = folder is null ? [] : Directory.GetFiles(folder, Path.GetFileName(path));
            return found.Length == 1 ? Path.GetFileName(found[0]) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private ViewSnapshot BuildView()
    {
        LogSource[] sources = [.. _sources];
        var visible = new List<int>();
        int total = 0;
        bool structured = false;
        for (int i = 0; i < sources.Length; i++)
        {
            if (sources[i].File is LogFile file && sources[i].Visible)
            {
                visible.Add(i);
                total += file.Count;
                structured |= sources[i].Structured;
            }
        }

        bool filtered = !_filter.IsEmpty;
        string key = string.Join(',', visible.Select(i => $"{sources[i].Id}:{sources[i].Generation}")) + $"|{_filterId}";
        if (key != _mapKey)
        {
            _mapKey = key;
            _mapId++;
            _order = null;
        }

        ViewMap map;
        bool scanning = false;
        bool provisional = false;

        if (visible.Count == 0)
        {
            map = new ViewMap { Id = _mapId, Sources = sources };
        }
        else if (visible.Count == 1)
        {
            LogSource source = sources[visible[0]];
            LogFile file = source.File!;
            int stable = file.StableCount;
            if (!filtered)
            {
                provisional = total > stable;
                map = new ViewMap { Id = _mapId, Sources = sources, Single = visible[0], Count = total };
            }
            else
            {
                scanning = source.ScannedTo < stable;
                var tail = new List<int>();
                if (!scanning)
                {
                    file.FindMatches(_filter, stable, total, tail.Add);
                }

                provisional = tail.Count > 0;
                int matchCount = source.Matches.Count;
                map = new ViewMap
                {
                    Id = _mapId,
                    Sources = sources,
                    Single = visible[0],
                    Matches = source.Matches,
                    MatchCount = matchCount,
                    Tail = [.. tail],
                    Count = matchCount + tail.Count,
                };
            }
        }
        else
        {
            if (_order is null)
            {
                StartMerge(sources, visible);
            }

            if (!Merge(sources, visible, filtered))
            {
                // Entries arrived that belong before rows already merged: start again in order.
                _mapId++;
                StartMerge(sources, visible);
                Merge(sources, visible, filtered);
            }

            foreach (int i in visible)
            {
                LogSource source = sources[i];
                scanning |= source.Times.Count < source.File!.StableCount || (filtered && source.ScannedTo < source.File.StableCount);
            }

            // An entry that is still being written has no settled place in time yet, so it is
            // shown at the end until it is complete.
            var tail = new List<long>();
            foreach (int i in visible)
            {
                LogSource source = sources[i];
                LogFile file = source.File!;
                int stable = file.StableCount;
                int count = file.Count;
                if (count <= stable || source.Times.Count < stable || (filtered && source.ScannedTo < stable))
                {
                    continue;
                }

                if (filtered)
                {
                    file.FindMatches(_filter, stable, count, entry => tail.Add(ViewMap.Pack(i, entry)));
                }
                else
                {
                    for (int entry = stable; entry < count; entry++)
                    {
                        tail.Add(ViewMap.Pack(i, entry));
                    }
                }
            }

            provisional = tail.Count > 0;
            int orderCount = _order!.Count;
            map = new ViewMap
            {
                Id = _mapId,
                Sources = sources,
                Order = _order,
                OrderCount = orderCount,
                OrderTail = [.. tail],
                Count = orderCount + tail.Count,
            };
        }

        return new ViewSnapshot(map, total, filtered, scanning, provisional, structured, BuildStrip(map));
    }

    private void StartMerge(LogSource[] sources, List<int> visible)
    {
        _order = new ChunkedList<long>();
        _lastMergedTime = long.MinValue;
        foreach (int i in visible)
        {
            sources[i].MergedTo = 0;
        }
    }

    /// <summary>
    /// Continues merging the visible files by time. Returns false if an entry turned up that
    /// should have come before rows already merged.
    /// </summary>
    private bool Merge(LogSource[] sources, List<int> visible, bool filtered)
    {
        while (true)
        {
            int best = -1;
            int bestEntry = 0;
            long bestTime = long.MaxValue;
            foreach (int i in visible)
            {
                LogSource source = sources[i];
                int entry;
                if (filtered)
                {
                    if (source.MergedTo >= source.Matches.Count)
                    {
                        continue;
                    }

                    entry = source.Matches[source.MergedTo];
                }
                else
                {
                    entry = source.MergedTo;
                }

                if (entry >= source.Times.Count)
                {
                    continue;
                }

                long time = source.Times[entry];
                if (time < bestTime)
                {
                    best = i;
                    bestEntry = entry;
                    bestTime = time;
                }
            }

            if (best < 0)
            {
                return true;
            }

            if (bestTime < _lastMergedTime)
            {
                return false;
            }

            _order!.Add(ViewMap.Pack(best, bestEntry));
            sources[best].MergedTo++;
            _lastMergedTime = bestTime;
        }
    }

    /// <summary>Summarises where the warnings and errors are, for the strip beside the scroll bar.</summary>
    private byte[] BuildStrip(ViewMap map)
    {
        long summarised = 0;
        foreach (LogSource source in map.Sources)
        {
            summarised += source.Severities.Count;
        }

        if (_stripFor == (map.Id, map.Count, summarised))
        {
            return _strip;
        }

        var strip = new byte[StripBuckets];
        int count = map.Count;
        for (int i = 0; i < count; i++)
        {
            (LogSource source, int entry) = map.Resolve(i);
            if (entry < source.Severities.Count)
            {
                byte severity = source.Severities[entry];
                if (severity != 0)
                {
                    int bucket = (int)((long)i * StripBuckets / count);
                    if (severity > strip[bucket])
                    {
                        strip[bucket] = severity;
                    }
                }
            }
        }

        _strip = strip;
        _stripFor = (map.Id, map.Count, summarised);
        return strip;
    }

    private void Publish(ViewSnapshot view)
    {
        ViewSnapshot? last = _last;
        bool same = last is not null &&
            last.Map.Id == view.Map.Id &&
            last.Count == view.Count &&
            last.Total == view.Total &&
            last.Scanning == view.Scanning &&
            last.Provisional == view.Provisional &&
            last.Structured == view.Structured &&
            ReferenceEquals(last.Strip, view.Strip) &&
            last.Sources.SequenceEqual(view.Sources) &&
            last.Sources.Select(s => s.Error).SequenceEqual(view.Sources.Select(s => s.Error)) &&
            last.Map.Tail.AsSpan().SequenceEqual(view.Map.Tail) &&
            last.Map.OrderTail.AsSpan().SequenceEqual(view.Map.OrderTail);

        if (!same)
        {
            _last = view;
            _ = _dispatcher.BeginInvoke(() => _onView(this, view));
        }
    }
}
