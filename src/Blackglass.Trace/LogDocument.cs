using System.Collections.Concurrent;
using System.IO;
using System.Windows.Threading;
using Blackglass.Trace.Core;

namespace Blackglass.Trace;

/// <summary>One log file inside a tab.</summary>
internal sealed class LogSource(int id, string path)
{
    /// <summary>Stands in for the file of a row that has no entry: a gap in a side-by-side tab.</summary>
    public static readonly LogSource None = new(0, string.Empty);

    private volatile bool _visible = true;
    private volatile int _side;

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

    /// <summary>Which pane of a side-by-side tab the file is shown in: 0 for the left, 1 for the right.</summary>
    public int Side
    {
        get => _side;
        set => _side = value;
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

    /// <summary>
    /// For a merged view: the source and entry of each row, packed together. In a side-by-side
    /// tab a row may instead hold <see cref="RowAligner.Gap"/>, meaning nothing is shown there.
    /// </summary>
    public ChunkedList<long>? Order { get; init; }

    /// <summary>The one row that may still change without the rows after it moving, or -1.</summary>
    public int Unsettled { get; init; } = -1;

    /// <summary>Changes whenever the <see cref="Unsettled"/> row may have changed.</summary>
    public long Stamp { get; init; }

    /// <summary>How many rows of <see cref="Order"/> this view uses. The list itself keeps growing.</summary>
    public int OrderCount { get; init; }

    /// <summary>For a merged view: entries still being written, shown after the merged rows.</summary>
    public long[] OrderTail { get; init; } = [];

    public int Count { get; init; }

    public static long Pack(int source, int entry) => ((long)source << 32) | (uint)entry;

    /// <summary>The source and entry a row shows, packed together.</summary>
    public long Packed(int viewIndex)
    {
        if (Order is not null)
        {
            return viewIndex < OrderCount ? Order[viewIndex] : OrderTail[viewIndex - OrderCount];
        }

        return Pack(Single, Matches is null ? viewIndex : viewIndex < MatchCount ? Matches[viewIndex] : Tail[viewIndex - MatchCount]);
    }

    /// <summary>The file and entry a row shows. A gap gives <see cref="LogSource.None"/>.</summary>
    public (LogSource Source, int Entry) Resolve(int viewIndex)
    {
        if (Order is not null)
        {
            long packed = viewIndex < OrderCount ? Order[viewIndex] : OrderTail[viewIndex - OrderCount];
            return packed == RowAligner.Gap
                ? (LogSource.None, -1)
                : (Sources[(int)(packed >> 32)], (int)(packed & 0xFFFFFFFF));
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

/// <summary>The right-hand pane of a side-by-side tab.</summary>
internal sealed record SideView(ViewMap Map, byte[] Strip, bool Structured);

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
    /// <summary>True while a file is still being read for the first time.</summary>
    public bool Reading { get; init; }

    /// <summary>How far through the background work is, while <see cref="Scanning"/>.</summary>
    public int Percent { get; init; } = 100;

    /// <summary>The right-hand pane, when the tab is side by side. <see cref="Map"/> is then the left.</summary>
    public SideView? Right { get; init; }

    /// <summary>How many entries are shown, not counting the gaps of a side-by-side tab.</summary>
    public int Shown { get; init; }

    public LogSource[] Sources => Map.Sources;

    public int Count => Map.Count;
}

/// <summary>Everything that decides which entries a tab shows.</summary>
internal sealed record ViewFilter(LogFilter Text, int Severities, long From, long To)
{
    /// <summary>One bit for each <see cref="LogSeverity"/>.</summary>
    public const int AllSeverities = 7;

    public static readonly ViewFilter Empty = new(LogFilter.Empty, AllSeverities, 0, long.MaxValue);

    /// <summary>True when severity or time rules entries out, whatever their text.</summary>
    public bool Narrows => Severities != AllSeverities || From > 0 || To < long.MaxValue;

    public bool IsEmpty => Text.IsEmpty && !Narrows;

    public bool SameAs(ViewFilter other) =>
        Text.SameAs(other.Text) && Severities == other.Severities && From == other.From && To == other.To;

    public bool Passes(long time, int severity) =>
        ((Severities >> severity) & 1) != 0 && time >= From && time <= To;
}

/// <summary>
/// The contents of one tab and the background work that goes with it: opening and indexing its
/// files, watching them for new entries, merging them by time and filtering. None of it runs on
/// the UI thread, so typing a filter or opening a huge file never makes the window stutter.
/// </summary>
internal sealed class LogDocument : IDisposable
{
    public const int StripBuckets = 256;

    // A very large file is indexed a slice at a time, so its first entries show straight away.
    private const long IndexSlice = 64L * 1024 * 1024;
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
    private ViewFilter _filter = ViewFilter.Empty;
    private int _filterId;
    private string _mapKey = string.Empty;
    private int _mapId;
    private ChunkedList<long>? _order;
    private long _lastMergedTime;
    private ViewSnapshot? _last;
    private bool _align = true;
    private bool _split;
    private RowAligner? _aligner;
    private readonly byte[][] _strip = [[], []];
    private readonly long[] _stripBuiltAt = new long[2];
    private readonly (int MapId, int Count, long Summarised)[] _stripFor = [(-1, -1, -1), (-1, -1, -1)];

    public LogDocument(Dispatcher dispatcher, Action<LogDocument, ViewSnapshot> onView)
    {
        _dispatcher = dispatcher;
        _onView = onView;
        _ = Task.Run(RunAsync);
    }

    /// <summary>Adds a file to the tab. Returns the existing source if it is already there.</summary>
    public LogSource? AddSource(string path, IReadOnlyCollection<LogSource> existing, int side)
    {
        if (existing.Any(s => string.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var source = new LogSource(Interlocked.Increment(ref _nextSourceId), path) { Side = side };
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

    /// <summary>Moves a file to the left (0) or right (1) pane.</summary>
    public void SetSide(LogSource source, int side) => Post(() => source.Side = side);

    /// <summary>Whether the two panes of a side-by-side tab are lined up by time.</summary>
    public void SetAlign(bool align) => Post(() => _align = align);

    public void SetFilter(ViewFilter filter) => Post(() =>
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
    public static int Find(ViewMap map, string text, int from, bool forward, CancellationToken cancellation)
    {
        int count = map.Count;
        if (count == 0 || text.Length == 0)
        {
            return -1;
        }

        LogFilter filter = LogFilter.Containing(text);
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
                    // Rows come from several files, or skip entries. Each file's entries still run
                    // in order, so search the stretch of each file this block of rows covers in
                    // one pass, then see which rows were hit.
                    var spans = new Dictionary<int, (int First, int Last)>();
                    for (int i = a; i < b; i++)
                    {
                        long packed = map.Packed(i);
                        if (packed == RowAligner.Gap)
                        {
                            continue;
                        }

                        int source = (int)(packed >> 32);
                        int entry = (int)(packed & 0xFFFFFFFF);
                        spans[source] = spans.TryGetValue(source, out (int First, int Last) span)
                            ? (Math.Min(span.First, entry), Math.Max(span.Last, entry))
                            : (entry, entry);
                    }

                    var hits = new HashSet<long>();
                    foreach ((int source, (int first, int last)) in spans)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        map.Sources[source].File?.FindMatches(filter, first, last + 1, entry => hits.Add(ViewMap.Pack(source, entry)));
                    }

                    for (int i = forward ? a : b - 1; hits.Count > 0 && (forward ? i < b : i >= a); i += forward ? 1 : -1)
                    {
                        if (hits.Contains(map.Packed(i)))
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

                try
                {
                    Publish(BuildView());
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // The file could not be read just now. The next pass tries again.
                }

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
                source.File = LogFile.Open(source.Path, indexBudget: IndexSlice);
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
        file.Refresh(IndexSlice);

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

        // Keep going for a short while rather than one small batch per pass, so a large file is
        // summarised and filtered quickly while the view still updates several times a second.
        long deadline = Environment.TickCount64 + 80;
        bool pending;
        do
        {
            pending = Step(source, file, stable);
        }
        while (pending && Environment.TickCount64 < deadline);

        return pending || !file.CaughtUp;
    }

    /// <summary>Summarises and filters the next batch of a file's entries. Returns true if more remain.</summary>
    private bool Step(LogSource source, LogFile file, int stable)
    {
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

        // Severity and time come from the summaries, so only entries already summarised are filtered.
        int ready = Math.Min(stable, source.Times.Count);
        if (!_filter.IsEmpty && source.ScannedTo < ready)
        {
            ViewFilter filter = _filter;
            bool narrows = filter.Narrows;
            int end = Math.Min(ready, source.ScannedTo + FilterBatch);
            file.FindMatches(filter.Text, source.ScannedTo, end, i =>
            {
                if (!narrows || filter.Passes(source.Times[i], source.Severities[i]))
                {
                    source.Matches.Add(i);
                }
            });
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

    /// <summary>Filters the entries at the end of a file that are still being written.</summary>
    private void FindInTail(LogSource source, int start, int end, Action<int> onMatch)
    {
        ViewFilter filter = _filter;
        LogFile file = source.File!;
        file.FindMatches(filter.Text, start, end, i =>
        {
            if (filter.Narrows)
            {
                LogEntry entry = file.GetEntry(i);
                if (!filter.Passes(entry.Timestamp?.Ticks ?? source.LastTime, (int)entry.Severity))
                {
                    return;
                }
            }

            onMatch(i);
        });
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

        // A tab is side by side once any of its files has been put on the right.
        bool split = sources.Any(s => s.Side == 1);
        _split = split;
        bool filtered = !_filter.IsEmpty;
        string key = string.Join(',', visible.Select(i => $"{sources[i].Id}:{sources[i].Generation}:{sources[i].Side}")) + $"|{_filterId}|{split}|{_align}";
        if (key != _mapKey)
        {
            _mapKey = key;
            _mapId++;
            _order = null;
        }

        ViewMap map;
        ViewMap? right = null;
        int shown;
        bool scanning = false;
        bool provisional = false;

        if (visible.Count == 0)
        {
            map = new ViewMap { Id = _mapId, Sources = sources };
            right = split ? map : null;
            shown = 0;
        }
        else if (visible.Count == 1 && !split)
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
                    FindInTail(source, stable, total, tail.Add);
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

            shown = map.Count;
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
                    FindInTail(source, stable, count, entry => tail.Add(ViewMap.Pack(i, entry)));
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
            shown = orderCount + tail.Count;
            if (split)
            {
                map = SideMap(sources, 0, tail);
                right = SideMap(sources, 1, tail);
            }
            else
            {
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
        }

        // How far through the work is: reading the files first, then summarising and filtering.
        long length = 0;
        long indexed = 0;
        long wanted = 0;
        long done = 0;
        bool reading = false;
        foreach (int i in visible)
        {
            LogSource source = sources[i];
            LogFile file = source.File!;
            reading |= !file.CaughtUp;
            length += file.Length;
            indexed += file.IndexedLength;
            wanted += file.StableCount;
            done += filtered ? Math.Min(source.Times.Count, source.ScannedTo) : source.Times.Count;
        }

        scanning |= reading;
        double progress = !scanning ? 1
            : reading ? (length == 0 ? 0 : (double)indexed / length)
            : (wanted == 0 ? 0 : (double)done / wanted);

        if (right is not null)
        {
            // Each pane lays out its columns for the kind of logs it holds.
            structured = visible.Any(i => sources[i].Side == 0 && sources[i].Structured);
        }

        return new ViewSnapshot(map, total, filtered, scanning, provisional, structured, BuildStrip(map, scanning, 0))
        {
            Reading = reading,
            Percent = (int)Math.Clamp(progress * 100, 0, 100),
            Shown = shown,
            Right = right is null ? null : new SideView(
                right,
                BuildStrip(right, scanning, 1),
                visible.Any(i => sources[i].Side == 1 && sources[i].Structured)),
        };
    }

    /// <summary>
    /// The rows of one pane of a side-by-side tab. Entries still being written go at the end,
    /// the left pane's first, each with a gap beside it when the panes are lined up.
    /// </summary>
    private ViewMap SideMap(LogSource[] sources, int side, List<long> tail)
    {
        RowAligner aligner = _aligner!;
        ChunkedList<long> rows = aligner.Rows(side);
        int count = rows.Count;
        var mine = new List<long>();
        if (aligner.Align)
        {
            foreach (int turn in new[] { 0, 1 })
            {
                foreach (long packed in tail)
                {
                    if (sources[(int)(packed >> 32)].Side == turn)
                    {
                        mine.Add(turn == side ? packed : RowAligner.Gap);
                    }
                }
            }
        }
        else
        {
            mine.AddRange(tail.Where(packed => sources[(int)(packed >> 32)].Side == side));
        }

        return new ViewMap
        {
            Id = _mapId,
            Sources = sources,
            Order = rows,
            OrderCount = count,
            OrderTail = [.. mine],
            Count = count + mine.Count,
            Unsettled = aligner.Unsettled,
            Stamp = aligner.Stamp,
        };
    }

    private void StartMerge(LogSource[] sources, List<int> visible)
    {
        _order = new ChunkedList<long>();
        _aligner = _split ? new RowAligner(_align, RowAligner.DefaultTolerance) : null;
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

            long packed = ViewMap.Pack(best, bestEntry);
            _order!.Add(packed);
            _aligner?.Add(sources[best].Side, packed, bestTime);
            sources[best].MergedTo++;
            _lastMergedTime = bestTime;
        }
    }

    /// <summary>Summarises where the warnings and errors are, for the strip beside the scroll bar.</summary>
    private byte[] BuildStrip(ViewMap map, bool busy, int side)
    {
        // While a large file is still loading, redraw the strip now and then rather than on every pass.
        if (busy && _strip[side].Length > 0 && Environment.TickCount64 - _stripBuiltAt[side] < 700)
        {
            return _strip[side];
        }

        _stripBuiltAt[side] = Environment.TickCount64;
        long summarised = 0;
        foreach (LogSource source in map.Sources)
        {
            summarised += source.Severities.Count;
        }

        // The last row of a side-by-side tab can change without either count changing.
        (int, int, long) state = (map.Id, map.Count, summarised + map.Stamp);
        if (_stripFor[side] == state)
        {
            return _strip[side];
        }

        var strip = new byte[StripBuckets];
        int count = map.Count;
        for (int i = 0; i < count; i++)
        {
            (LogSource source, int entry) = map.Resolve(i);
            if (entry >= 0 && entry < source.Severities.Count)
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

        _strip[side] = strip;
        _stripFor[side] = state;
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
            last.Reading == view.Reading &&
            last.Percent == view.Percent &&
            last.Provisional == view.Provisional &&
            last.Structured == view.Structured &&
            ReferenceEquals(last.Strip, view.Strip) &&
            last.Sources.SequenceEqual(view.Sources) &&
            last.Sources.Select(s => s.Error).SequenceEqual(view.Sources.Select(s => s.Error)) &&
            last.Map.Tail.AsSpan().SequenceEqual(view.Map.Tail) &&
            last.Map.OrderTail.AsSpan().SequenceEqual(view.Map.OrderTail) &&
            last.Map.Stamp == view.Map.Stamp &&
            last.Shown == view.Shown &&
            (last.Right is null) == (view.Right is null) &&
            (view.Right is null || (
                last.Right!.Map.Count == view.Right.Map.Count &&
                last.Right.Structured == view.Right.Structured &&
                ReferenceEquals(last.Right.Strip, view.Right.Strip) &&
                last.Right.Map.OrderTail.AsSpan().SequenceEqual(view.Right.Map.OrderTail)));

        if (!same)
        {
            _last = view;
            _ = _dispatcher.BeginInvoke(() => _onView(this, view));
        }
    }
}
