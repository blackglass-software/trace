using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Blackglass.Trace.Core;

namespace Blackglass.Trace;

/// <summary>The contents of one tab: a grid over one or more log files.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "Closed explicitly by the window that owns the tab.")]
public partial class LogTabView : UserControl
{
    private const int MaxRowsToCopy = 50_000;

    private readonly RowList _rows = new();
    private readonly LogDocument _document;
    private readonly List<LogSource> _sources = [];
    private ScrollViewer? _scrollViewer;
    private CancellationTokenSource? _findCancellation;
    private bool _firstView = true;
    private bool _structuredLayout = true;

    public LogTabView()
    {
        InitializeComponent();
        List.ItemsSource = _rows;
        _document = new LogDocument(Dispatcher, OnView);

        List.SizeChanged += (_, _) => FitTextColumn();
        foreach (GridViewColumn column in new[] { ComponentColumn, TimeColumn })
        {
            System.ComponentModel.DependencyPropertyDescriptor
                .FromProperty(GridViewColumn.WidthProperty, typeof(GridViewColumn))
                .AddValueChanged(column, (_, _) => FitTextColumn());
        }

        Strip.Jump += position =>
        {
            if (_rows.Count > 0)
            {
                int index = Math.Min(_rows.Count - 1, (int)(position * _rows.Count));
                List.SelectedIndex = index;
                List.ScrollIntoView(List.SelectedItem);
            }
        };
    }

    /// <summary>Raised when the tab's title, files or counts change.</summary>
    internal event Action? Changed;

    /// <summary>Raised when the selected entry changes.</summary>
    internal event Action? SelectionChanged;

    /// <summary>Raised when a row is right-clicked.</summary>
    internal event Action<LogRow>? RowMenuRequested;

    internal IReadOnlyList<LogSource> Sources => _sources;

    internal ViewSnapshot? View { get; private set; }

    internal string QuickFilter { get; set; } = string.Empty;

    /// <summary>Which severities are shown: one bit for each <see cref="LogSeverity"/>.</summary>
    internal int Severities { get; set; } = ViewFilter.AllSeverities;

    /// <summary>Only entries from this time on are shown, if set.</summary>
    internal DateTime? From { get; set; }

    /// <summary>Only entries up to this time are shown, if set.</summary>
    internal DateTime? To { get; set; }

    internal string Title => _sources.Count switch
    {
        0 => "Empty",
        1 => _sources[0].Name,
        _ => string.Create(CultureInfo.CurrentCulture, $"{_sources[0].Name} +{_sources.Count - 1}"),
    };

    internal LogRow? SelectedRow => List.SelectedItems.Count == 1 ? List.SelectedItem as LogRow : null;

    internal int SelectedCount => List.SelectedItems.Count;

    /// <summary>Adds a file to this tab. A file that is already in the tab is not added twice.</summary>
    internal bool AddFile(string path)
    {
        LogSource? source = _document.AddSource(path, _sources);
        if (source is null)
        {
            return false;
        }

        _sources.Add(source);
        Changed?.Invoke();
        return true;
    }

    internal void RemoveFile(LogSource source)
    {
        if (_sources.Remove(source))
        {
            _document.RemoveSource(source);
            Changed?.Invoke();
        }
    }

    internal void SetVisible(LogSource source, bool visible) => _document.SetVisible(source, visible);

    internal void SetFilter(ViewFilter filter) => _document.SetFilter(filter);

    internal void Close()
    {
        _findCancellation?.Cancel();
        _document.Dispose();
    }

    internal void FocusList() => List.Focus();

    /// <summary>Selects the next or previous row containing the text, without hiding anything.</summary>
    internal async Task<bool> FindAsync(string text, bool forward)
    {
        ViewSnapshot? view = View;
        if (view is null || text.Length == 0)
        {
            return false;
        }

        _findCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _findCancellation = cancellation;
        int from = List.SelectedIndex >= 0 ? List.SelectedIndex : (forward ? -1 : view.Count);

        int found;
        try
        {
            found = await Task.Run(() => LogDocument.Find(view, text, from, forward, cancellation.Token), cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            return true;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            return false;
        }

        if (found < 0 || !ReferenceEquals(View?.Map.Order, view.Map.Order) || View?.Map.Id != view.Map.Id || found >= _rows.Count)
        {
            return found >= 0;
        }

        List.SelectedIndex = found;
        List.ScrollIntoView(List.SelectedItem);
        return true;
    }

    private void OnView(LogDocument document, ViewSnapshot view)
    {
        LogRow? selected = SelectedRow;
        bool wasAtEnd = _firstView || IsScrolledToEnd();
        int oldCount = _rows.Count;

        View = view;
        SetStructuredLayout(view.Structured || view.Count == 0);
        bool rowsMoved = _rows.Apply(view);
        Strip.Show(view.Strip);

        if (rowsMoved && selected is not null)
        {
            int index = _rows.IndexOfEntry(selected.Source, selected.Index);
            if (index >= 0)
            {
                List.SelectedIndex = index;
                if (!wasAtEnd)
                {
                    List.ScrollIntoView(List.SelectedItem);
                }
            }
        }

        // Follow the log while the view is at the end, like a terminal does. Scroll up to stop.
        if (wasAtEnd && _rows.Count > 0 && (_firstView || _rows.Count != oldCount || rowsMoved))
        {
            List.ScrollIntoView(_rows[_rows.Count - 1]);
        }

        if (view.Total > 0)
        {
            _firstView = false;
        }

        string? problem = string.Join("\n", view.Sources.Where(s => s.Error is not null).Select(s => $"Could not open {s.Path}\n{s.Error}"));
        Message.Text = problem;
        Message.Visibility = view.Count == 0 && problem.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        Changed?.Invoke();
    }

    /// <summary>
    /// A plain text log has no severity, component or time, so those columns are removed rather
    /// than shown empty, and the text gets the full width.
    /// </summary>
    private void SetStructuredLayout(bool structured)
    {
        if (structured == _structuredLayout)
        {
            return;
        }

        _structuredLayout = structured;
        Columns.Columns.Clear();
        if (structured)
        {
            Columns.Columns.Add(StatusColumn);
            Columns.Columns.Add(ComponentColumn);
            Columns.Columns.Add(TimeColumn);
        }

        Columns.Columns.Add(TextColumn);
        FitTextColumn();
    }

    /// <summary>Gives the log text whatever width the other columns leave, so nothing scrolls sideways.</summary>
    private void FitTextColumn()
    {
        double others = 0;
        foreach (GridViewColumn column in Columns.Columns)
        {
            if (!ReferenceEquals(column, TextColumn))
            {
                others += column.ActualWidth;
            }
        }

        const double ScrollBarAndPadding = 16;
        TextColumn.Width = Math.Max(200, List.ActualWidth - others - ScrollBarAndPadding);
    }

    private bool IsScrolledToEnd()
    {
        _scrollViewer ??= FindDescendant<ScrollViewer>(List);
        return _scrollViewer is null
            || _scrollViewer.VerticalOffset + _scrollViewer.ViewportHeight >= _scrollViewer.ExtentHeight - 1;
    }

    private static T? FindDescendant<T>(DependencyObject parent)
        where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                return match;
            }

            if (FindDescendant<T>(child) is T nested)
            {
                return nested;
            }
        }

        return null;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => SelectionChanged?.Invoke();

    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control)
        {
            return;
        }

        if (e.Key == Key.C)
        {
            CopySelection();
            e.Handled = true;
        }
        else if (e.Key == Key.A && _rows.Count > MaxRowsToCopy)
        {
            // Selecting millions of rows would mean reading the whole file for no benefit.
            e.Handled = true;
        }
    }

    private void OnListRightClick(object sender, MouseButtonEventArgs e)
    {
        // Right-clicking a row selects it first, so the menu is always about the row under the pointer.
        if (SelectedRow is LogRow row && e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(List, source) is ListViewItem)
        {
            RowMenuRequested?.Invoke(row);
            e.Handled = true;
        }
    }

    internal void CopySelection()

    {
        if (List.SelectedItems.Count == 0 || List.SelectedItems.Count > MaxRowsToCopy)
        {
            return;
        }

        var text = new StringBuilder();
        foreach (LogRow row in List.SelectedItems.OfType<LogRow>().OrderBy(r => r.ViewIndex))
        {
            if (row.Time.Length > 0)
            {
                text.Append(row.Time).Append('\t');
            }

            if (row.Component.Length > 0)
            {
                text.Append(row.Component).Append('\t');
            }

            text.AppendLine(row.Entry.Message);
        }

        try
        {
            Clipboard.SetText(text.ToString());
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Another application is holding the clipboard open. Nothing useful to do about it.
        }
    }
}
