using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows.Threading;
using Blackglass.Trace.Core;

namespace Blackglass.Trace;

/// <summary>One row of the grid: a parsed entry plus the text shown in each column.</summary>
internal sealed class LogRow
{
    private const int MaxRowText = 2000;

    public LogRow(int index, int generation, LogEntry entry)
    {
        Index = index;
        Generation = generation;
        Entry = entry;
        Text = SingleLine(entry.Message);
        Time = entry.Timestamp is DateTime t
            ? string.Create(CultureInfo.CurrentCulture, $"{t:d} {t:HH:mm:ss.fff}")
            : string.Empty;
    }

    public int Index { get; }

    public int Generation { get; }

    public LogEntry Entry { get; }

    public string Text { get; }

    public string Time { get; }

    public string Component => Entry.Component;

    public string Thread => Entry.Thread;

    public LogSeverity Severity => Entry.Severity;

    public override bool Equals(object? obj) =>
        obj is LogRow other && other.Index == Index && other.Generation == Generation;

    public override int GetHashCode() => HashCode.Combine(Index, Generation);

    /// <summary>Flattens a message onto one line so every row has the same height.</summary>
    private static string SingleLine(string message)
    {
        ReadOnlySpan<char> span = message.AsSpan();
        if (span.Length > MaxRowText)
        {
            span = span[..MaxRowText];
        }

        if (span.IndexOfAny('\r', '\n', '\t') < 0)
        {
            return span.Length == message.Length ? message : span.ToString();
        }

        var builder = new System.Text.StringBuilder(span.Length);
        bool lastWasSpace = false;
        foreach (char c in span)
        {
            if (c is '\r' or '\n' or '\t')
            {
                if (!lastWasSpace)
                {
                    builder.Append(' ');
                    lastWasSpace = true;
                }
            }
            else
            {
                builder.Append(c);
                lastWasSpace = c == ' ';
            }
        }

        return builder.ToString();
    }
}

/// <summary>What the grid should currently show, produced by the background worker.</summary>
internal sealed record ViewSnapshot(
    LogFile File,
    int Generation,
    int FilterId,
    string Filter,
    ChunkedList<int>? Matches,
    int MatchCount,
    int[] TailMatches,
    int Total,
    bool HasProvisional,
    bool Scanning,
    bool Structured)
{
    public int Count => Matches is null ? Total : MatchCount + TailMatches.Length;

    public bool SameAs(ViewSnapshot? other) =>
        other is not null &&
        ReferenceEquals(File, other.File) &&
        Generation == other.Generation &&
        FilterId == other.FilterId &&
        MatchCount == other.MatchCount &&
        Total == other.Total &&
        HasProvisional == other.HasProvisional &&
        Scanning == other.Scanning &&
        Structured == other.Structured &&
        TailMatches.AsSpan().SequenceEqual(other.TailMatches);
}

/// <summary>
/// The grid's data source. It looks like a list of every row, but rows are only read from the
/// file and parsed when the grid asks for them, so a log with millions of entries costs no more
/// than the handful on screen.
/// </summary>
internal sealed class RowList : IList, INotifyCollectionChanged, INotifyPropertyChanged
{
    private const int MaxIncrementalAdds = 200;
    private const int MaxCachedRows = 4000;

    private readonly Dictionary<int, LogRow> _cache = [];
    private ViewSnapshot? _view;
    private int _count;

    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    public event PropertyChangedEventHandler? PropertyChanged;

    public int Count => _count;

    public bool IsFixedSize => false;

    public bool IsReadOnly => true;

    public bool IsSynchronized => false;

    public object SyncRoot => this;

    public object? this[int index]
    {
        get => GetRow(index);
        set => throw new NotSupportedException();
    }

    /// <summary>Switches to a new view. Returns true if existing rows may have moved or changed.</summary>
    public bool Apply(ViewSnapshot? view)
    {
        ViewSnapshot? old = _view;
        int oldCount = _count;
        int newCount = view?.Count ?? 0;

        bool appendOnly =
            old is not null && view is not null &&
            ReferenceEquals(old.File, view.File) &&
            old.Generation == view.Generation &&
            old.FilterId == view.FilterId &&
            !old.HasProvisional &&
            newCount >= oldCount &&
            newCount - oldCount <= MaxIncrementalAdds;

        _view = view;
        _count = newCount;

        if (appendOnly)
        {
            if (newCount == oldCount)
            {
                return false;
            }

            for (int i = oldCount; i < newCount; i++)
            {
                CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, GetRow(i), i));
            }

            RaiseCountChanged();
            return false;
        }

        _cache.Clear();
        CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        RaiseCountChanged();
        return true;
    }

    /// <summary>Finds where an entry sits in the current view, or -1 if the filter hides it.</summary>
    public int ViewIndexOfEntry(int entryIndex)
    {
        ViewSnapshot? view = _view;
        if (view is null || entryIndex < 0)
        {
            return -1;
        }

        if (view.Matches is null)
        {
            return entryIndex < _count ? entryIndex : -1;
        }

        int low = 0;
        int high = view.MatchCount - 1;
        while (low <= high)
        {
            int mid = low + ((high - low) / 2);
            int value = view.Matches[mid];
            if (value == entryIndex)
            {
                return mid;
            }

            if (value < entryIndex)
            {
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        int tail = Array.IndexOf(view.TailMatches, entryIndex);
        return tail < 0 ? -1 : view.MatchCount + tail;
    }

    public int IndexOf(object? value) =>
        value is LogRow row && _view is not null && row.Generation == _view.Generation
            ? ViewIndexOfEntry(row.Index)
            : -1;

    public bool Contains(object? value) => IndexOf(value) >= 0;

    public IEnumerator GetEnumerator()
    {
        for (int i = 0; i < _count; i++)
        {
            yield return GetRow(i);
        }
    }

    public void CopyTo(Array array, int index)
    {
        for (int i = 0; i < _count; i++)
        {
            array.SetValue(GetRow(i), index + i);
        }
    }

    public int Add(object? value) => throw new NotSupportedException();

    public void Clear() => throw new NotSupportedException();

    public void Insert(int index, object? value) => throw new NotSupportedException();

    public void Remove(object? value) => throw new NotSupportedException();

    public void RemoveAt(int index) => throw new NotSupportedException();

    private LogRow GetRow(int viewIndex)
    {
        ViewSnapshot? view = _view;
        ArgumentOutOfRangeException.ThrowIfNegative(viewIndex);
        if (view is null || viewIndex >= _count)
        {
            throw new ArgumentOutOfRangeException(nameof(viewIndex));
        }

        int entryIndex = view.Matches is null
            ? viewIndex
            : viewIndex < view.MatchCount ? view.Matches[viewIndex] : view.TailMatches[viewIndex - view.MatchCount];

        if (_cache.TryGetValue(entryIndex, out LogRow? row))
        {
            return row;
        }

        LogEntry entry;
        try
        {
            entry = view.File.GetEntry(entryIndex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException or ArgumentOutOfRangeException or InvalidOperationException)
        {
            // The file changed or went away underneath us. Show an empty row rather than fail;
            // the next refresh will put things right.
            entry = new LogEntry { Message = string.Empty };
        }

        row = new LogRow(entryIndex, view.Generation, entry);
        if (_cache.Count >= MaxCachedRows)
        {
            _cache.Clear();
        }

        _cache[entryIndex] = row;
        return row;
    }

    private void RaiseCountChanged()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }
}

/// <summary>
/// An open log and the background work that goes with it: opening and indexing the file,
/// watching it for new entries, and filtering. None of it runs on the UI thread, so typing in
/// the filter box or opening a huge file never makes the window stutter.
/// </summary>
internal sealed class LogDocument : IDisposable
{
    private const int FilterBatch = 50_000;
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(400);

    private readonly Dispatcher _dispatcher;
    private readonly Action<LogDocument, ViewSnapshot> _onView;
    private readonly Action<LogDocument, string> _onFailed;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _wake = new(0);
    private volatile FilterRequest _request;

    public LogDocument(
        string path,
        string filter,
        Dispatcher dispatcher,
        Action<LogDocument, ViewSnapshot> onView,
        Action<LogDocument, string> onFailed)
    {
        Path = path;
        _request = new FilterRequest(filter, 0);
        _dispatcher = dispatcher;
        _onView = onView;
        _onFailed = onFailed;
        _ = Task.Run(RunAsync);
    }

    public string Path { get; }

    public void SetFilter(string text)
    {
        FilterRequest current = _request;
        if (current.Text != text)
        {
            _request = new FilterRequest(text, current.Id + 1);
            _wake.Release();
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _wake.Release();
    }

    private async Task RunAsync()
    {
        LogFile file;
        try
        {
            file = LogFile.Open(Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or System.Security.SecurityException)
        {
            _ = _dispatcher.BeginInvoke(() => _onFailed(this, ex.Message));
            return;
        }

        using (file)
        {
            FilterState state = new(_request, file.Generation);
            ViewSnapshot? last = null;
            bool structured = false;
            int structureSampled = 0;

            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    file.Refresh();

                    FilterRequest request = _request;
                    if (state.Id != request.Id || state.Generation != file.Generation)
                    {
                        if (state.Generation != file.Generation)
                        {
                            structured = false;
                            structureSampled = 0;
                        }

                        state = new FilterState(request, file.Generation);
                    }

                    int stable = file.StableCount;
                    int total = file.Count;

                    if (!structured && structureSampled < 200 && total > structureSampled)
                    {
                        int end = Math.Min(total, 200);
                        for (int i = structureSampled; i < end && !structured; i++)
                        {
                            structured = file.GetEntry(i).Format != LogEntryFormat.Plain;
                        }

                        structureSampled = end;
                    }

                    if (state.Text.Length == 0)
                    {
                        Publish(new ViewSnapshot(file, state.Generation, state.Id, state.Text, null, 0, [], total, total > stable, false, structured));
                    }
                    else
                    {
                        bool superseded = false;
                        while (state.ScannedTo < stable && !_stop.IsCancellationRequested)
                        {
                            int end = Math.Min(stable, state.ScannedTo + FilterBatch);
                            file.FindMatches(state.Text, state.ScannedTo, end, state.Matches.Add);
                            state.ScannedTo = end;

                            if (_request.Id != state.Id)
                            {
                                superseded = true;
                                break;
                            }

                            if (end < stable)
                            {
                                Publish(new ViewSnapshot(file, state.Generation, state.Id, state.Text, state.Matches, state.Matches.Count, [], total, false, true, structured));
                            }
                        }

                        if (superseded)
                        {
                            continue;
                        }

                        var tail = new List<int>();
                        file.FindMatches(state.Text, stable, total, tail.Add);
                        Publish(new ViewSnapshot(file, state.Generation, state.Id, state.Text, state.Matches, state.Matches.Count, [.. tail], total, tail.Count > 0, false, structured));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A network blip or a locked file: try again on the next pass.
                }

                try
                {
                    await _wake.WaitAsync(PollInterval, _stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }

            void Publish(ViewSnapshot view)
            {
                if (!view.SameAs(last))
                {
                    last = view;
                    _ = _dispatcher.BeginInvoke(() => _onView(this, view));
                }
            }
        }
    }

    private sealed record FilterRequest(string Text, int Id);

    private sealed class FilterState(FilterRequest request, int generation)
    {
        public string Text { get; } = request.Text;

        public int Id { get; } = request.Id;

        public int Generation { get; } = generation;

        public ChunkedList<int> Matches { get; } = new();

        public int ScannedTo { get; set; }
    }
}
