using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using Blackglass.Trace.Core;

namespace Blackglass.Trace;

/// <summary>One row of the grid: a parsed entry plus the text shown in each column.</summary>
internal sealed class LogRow
{
    private const int MaxRowText = 2000;

    public LogRow(LogSource source, int index, int viewIndex, int mapId, LogEntry entry)
    {
        Source = source;
        Index = index;
        ViewIndex = viewIndex;
        MapId = mapId;
        Generation = source.Generation;
        Entry = entry;
        Text = SingleLine(entry.Message);
        Time = entry.Timestamp is DateTime t
            ? string.Create(CultureInfo.CurrentCulture, $"{t:d} {t:HH:mm:ss.fff}")
            : string.Empty;
    }

    public LogSource Source { get; }

    /// <summary>True for a row of a side-by-side tab where this side has nothing to show.</summary>
    public bool IsGap => ReferenceEquals(Source, LogSource.None);

    public int Index { get; }

    public int ViewIndex { get; }

    public int MapId { get; }

    public int Generation { get; }

    public LogEntry Entry { get; }

    public string Text { get; }

    public string Time { get; }

    public string Component => Entry.Component;

    public LogSeverity Severity => Entry.Severity;

    public override bool Equals(object? obj) =>
        obj is LogRow other && ReferenceEquals(other.Source, Source) && other.Index == Index && other.Generation == Generation;

    public override int GetHashCode() => HashCode.Combine(Source.Id, Index, Generation);

    /// <summary>An empty row. Each one is told apart by where it is in the view.</summary>
    public static LogRow Gap(int viewIndex, int mapId) =>
        new(LogSource.None, -1 - viewIndex, viewIndex, mapId, new LogEntry { Message = string.Empty });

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
    private ViewMap? _view;
    private bool _provisional;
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

    /// <summary>
    /// Switches to a new view. Returns true if existing rows may have moved or changed.
    /// <paramref name="provisional"/> says the last rows are still being written and may change.
    /// </summary>
    public bool Apply(ViewMap? view, bool provisional)
    {
        ViewMap? old = _view;
        int oldCount = _count;
        int newCount = view?.Count ?? 0;

        bool appendOnly =
            old is not null && view is not null &&
            old.Id == view.Id &&
            !_provisional &&
            newCount >= oldCount &&
            newCount - oldCount <= MaxIncrementalAdds;

        _view = view;
        _provisional = provisional;
        _count = newCount;

        if (appendOnly)
        {
            // The last row of a side-by-side tab may have gained or lost its entry on this side.
            int unsettled = old!.Unsettled;
            if (unsettled >= 0 && unsettled < oldCount && old.Stamp != view!.Stamp)
            {
                _cache.Remove(unsettled, out LogRow? before);
                LogRow now = GetRow(unsettled);
                if (!now.Equals(before))
                {
                    CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(
                        NotifyCollectionChangedAction.Replace, now, before ?? LogRow.Gap(unsettled, view.Id), unsettled));
                }
            }

            for (int i = oldCount; i < newCount; i++)
            {
                CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, GetRow(i), i));
            }

            if (newCount != oldCount)
            {
                RaiseCountChanged();
            }

            return false;
        }

        _cache.Clear();
        CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        RaiseCountChanged();
        return true;
    }

    /// <summary>Finds where an entry sits in the current view, or -1 if it is not shown.</summary>
    public int IndexOfEntry(LogSource source, int entry) => _view?.IndexOf(source, entry) ?? -1;

    public int IndexOf(object? value)
    {
        if (value is not LogRow row || _view is null || row.Generation != row.Source.Generation)
        {
            return -1;
        }

        return row.MapId == _view.Id && row.ViewIndex < _count
            ? row.ViewIndex
            : _view.IndexOf(row.Source, row.Index);
    }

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
        ViewMap? view = _view;
        ArgumentOutOfRangeException.ThrowIfNegative(viewIndex);
        if (view is null || viewIndex >= _count)
        {
            throw new ArgumentOutOfRangeException(nameof(viewIndex));
        }

        if (_cache.TryGetValue(viewIndex, out LogRow? row))
        {
            return row;
        }

        (LogSource source, int entryIndex) = view.Resolve(viewIndex);
        LogEntry entry;
        bool failed = false;
        try
        {
            entry = entryIndex < 0 ? new LogEntry { Message = string.Empty }
                : source.File?.GetEntry(entryIndex) ?? new LogEntry { Message = string.Empty };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException or ArgumentOutOfRangeException or InvalidOperationException)
        {
            // The file changed or went away underneath us. Show an empty row rather than fail,
            // and do not remember it, so the row is read again the next time it is drawn.
            entry = new LogEntry { Message = string.Empty };
            failed = true;
        }

        row = entryIndex < 0 ? LogRow.Gap(viewIndex, view.Id) : new LogRow(source, entryIndex, viewIndex, view.Id, entry);
        if (_cache.Count >= MaxCachedRows)
        {
            _cache.Clear();
        }

        if (!failed)
        {
            _cache[viewIndex] = row;
        }

        return row;
    }

    private void RaiseCountChanged()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }
}
