using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Blackglass.Trace;

/// <summary>
/// The contents of one tab: one or more log files in a single grid, or in two grids side by
/// side that can be lined up by time.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "Closed explicitly by the window that owns the tab.")]
internal sealed class LogTabView : Grid
{
    private readonly LogDocument _document;
    private readonly List<LogSource> _sources = [];
    private readonly LogPane _left = new();
    private readonly LogPane _right = new() { Visibility = Visibility.Collapsed };
    private readonly GridSplitter _splitter;
    private readonly TextBlock _message;
    private readonly StackPanel _alignSwitch;
    private readonly CheckBox _alignBox;
    private LogPane _activePane;
    private CancellationTokenSource? _findCancellation;
    private bool _aligned = true;
    private bool _shownSplit;
    private bool _changingSelection;

    public LogTabView()
    {
        _activePane = _left;
        _document = new LogDocument(Dispatcher, OnView);

        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });

        _splitter = new GridSplitter
        {
            Width = 5,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            BorderThickness = new Thickness(1, 0, 1, 0),
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            Visibility = Visibility.Collapsed,
        };
        _splitter.SetResourceReference(BackgroundProperty, "Surface");
        _splitter.SetResourceReference(Control.BorderBrushProperty, "Border");

        _message = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 560,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        _message.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");

        // The switch that lines the two panes up by time sits at the end of the right pane's caption.
        _alignBox = new CheckBox { IsChecked = true };
        AutomationProperties.SetName(_alignBox, "Align by time");
        _alignBox.Checked += (_, _) => SetAligned(true, byUser: true);
        _alignBox.Unchecked += (_, _) => SetAligned(false, byUser: true);
        var alignLabel = new TextBlock { Text = "Align by time", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) };
        alignLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        _alignSwitch = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Background = Brushes.Transparent,
            ToolTip = "Keeps the two sides level, so entries from the same moment sit side by side.\nAn empty row means the other side has nothing at that moment.",
        };
        _alignSwitch.Children.Add(_alignBox);
        _alignSwitch.Children.Add(alignLabel);
        alignLabel.MouseLeftButtonUp += (_, _) => _alignBox.IsChecked = _alignBox.IsChecked != true;

        SetColumn(_splitter, 1);
        SetColumn(_right, 2);
        SetColumnSpan(_message, 3);
        Children.Add(_left);
        Children.Add(_splitter);
        Children.Add(_right);
        Children.Add(_message);

        foreach (LogPane pane in new[] { _left, _right })
        {
            LogPane other = ReferenceEquals(pane, _left) ? _right : _left;
            pane.Activated += () => Activate(pane);
            pane.RowMenuRequested += row => RowMenuRequested?.Invoke(row);
            pane.SelectionChanged += () =>
            {
                if (_changingSelection)
                {
                    return;
                }

                // Only one pane has a selection at a time, so it is always clear which entry
                // the details below belong to.
                if (pane.SelectedCount > 0)
                {
                    Activate(pane);
                    _changingSelection = true;
                    other.ClearSelection();
                    _changingSelection = false;
                }

                SelectionChanged?.Invoke();
            };
            pane.Scrolled += offset =>
            {
                if (_shownSplit && _aligned)
                {
                    other.ScrollTo(offset);
                }
            };
        }
    }

    /// <summary>Raised when the tab's title, files or counts change.</summary>
    internal event Action? Changed;

    /// <summary>Raised when the selected entry changes.</summary>
    internal event Action? SelectionChanged;

    /// <summary>Raised when a row is right-clicked.</summary>
    internal event Action<LogRow?>? RowMenuRequested;

    /// <summary>Raised when the Align by time switch is used.</summary>
    internal event Action<bool>? AlignChanged;

    internal IReadOnlyList<LogSource> Sources => _sources;

    internal ViewSnapshot? View { get; private set; }

    internal string QuickFilter { get; set; } = string.Empty;

    /// <summary>Which severities are shown: one bit for each <see cref="Core.LogSeverity"/>.</summary>
    internal int Severities { get; set; } = ViewFilter.AllSeverities;

    /// <summary>Only entries from this time on are shown, if set.</summary>
    internal DateTime? From { get; set; }

    /// <summary>Only entries up to this time are shown, if set.</summary>
    internal DateTime? To { get; set; }

    /// <summary>True when some of the tab's files are shown in a second pane on the right.</summary>
    internal bool IsSplit => _sources.Any(s => s.Side == 1);

    /// <summary>Whether the two panes are lined up by time.</summary>
    internal bool Aligned
    {
        get => _aligned;
        set => SetAligned(value, byUser: false);
    }

    internal string Title => IsSplit ? $"{SideTitle(0)} | {SideTitle(1)}" : SideTitle(0);

    internal LogRow? SelectedRow => _activePane.SelectedRow;

    internal int SelectedCount => _activePane.SelectedCount;

    /// <summary>
    /// Adds a file to this tab, on the given side or, by default, the side being used. A file
    /// that is already in the tab is not added twice.
    /// </summary>
    internal bool AddFile(string path, int side = -1)
    {
        side = side >= 0 ? side : IsSplit && ReferenceEquals(_activePane, _right) ? 1 : 0;
        LogSource? source = _document.AddSource(path, _sources, side);
        if (source is null)
        {
            return false;
        }

        _sources.Add(source);
        SidesChanged();
        return true;
    }

    internal void RemoveFile(LogSource source)
    {
        if (_sources.Remove(source))
        {
            _document.RemoveSource(source);
            SidesChanged();
        }
    }

    /// <summary>Moves a file to the left (0) or right (1) pane.</summary>
    internal void SetSide(LogSource source, int side)
    {
        if (_sources.Contains(source) && source.Side != side)
        {
            _document.SetSide(source, side);
            source.Side = side;
            SidesChanged();
        }
    }

    /// <summary>Ends side by side: every file goes back into one grid, merged by time.</summary>
    internal void MergeSides()
    {
        foreach (LogSource source in _sources)
        {
            _document.SetSide(source, 0);
            source.Side = 0;
        }

        SidesChanged();
    }

    internal void SetVisible(LogSource source, bool visible) => _document.SetVisible(source, visible);

    internal void SetFilter(ViewFilter filter) => _document.SetFilter(filter);

    internal void Close()
    {
        _findCancellation?.Cancel();
        _document.Dispose();
    }

    internal void FocusList() => _activePane.FocusList();

    internal void CopySelection(bool textOnly = false) => _activePane.CopySelection(textOnly);

    /// <summary>Selects the next or previous row containing the text, without hiding anything.</summary>
    internal async Task<bool> FindAsync(string text, bool forward)
    {
        LogPane pane = _activePane;
        ViewMap? map = pane.Map;
        if (map is null || text.Length == 0)
        {
            return false;
        }

        _findCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _findCancellation = cancellation;
        int from = pane.SelectedIndex >= 0 ? pane.SelectedIndex : (forward ? -1 : map.Count);

        int found;
        try
        {
            found = await Task.Run(() => LogDocument.Find(map, text, from, forward, cancellation.Token), cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            return true;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            return false;
        }

        if (found < 0 || !ReferenceEquals(pane.Map?.Order, map.Order) || pane.Map?.Id != map.Id || found >= pane.Count)
        {
            return found >= 0;
        }

        pane.Select(found);
        return true;
    }

    private string SideTitle(int side)
    {
        List<LogSource> files = [.. _sources.Where(s => s.Side == side)];
        return files.Count switch
        {
            0 => "Empty",
            1 => files[0].Name,
            _ => string.Create(CultureInfo.CurrentCulture, $"{files[0].Name} +{files.Count - 1}"),
        };
    }

    private void SetAligned(bool aligned, bool byUser)
    {
        if (aligned == _aligned)
        {
            return;
        }

        _aligned = aligned;
        _alignBox.IsChecked = aligned;
        _document.SetAlign(aligned);
        if (byUser)
        {
            AlignChanged?.Invoke(aligned);
        }
    }

    private void Activate(LogPane pane)
    {
        if (!ReferenceEquals(pane, _activePane))
        {
            _activePane = pane;
            ShowCaptions();
            SelectionChanged?.Invoke();
        }
    }

    /// <summary>Called whenever files are added, removed or moved between the sides.</summary>
    private void SidesChanged()
    {
        // With nothing left on the left there is nothing to be beside, so the right's files move over.
        if (_sources.Count > 0 && _sources.All(s => s.Side == 1))
        {
            MergeSides();
            return;
        }

        ShowSplit();
        Changed?.Invoke();
    }

    /// <summary>Brings the second pane in or takes it away, to match where the files are.</summary>
    private void ShowSplit()
    {
        bool split = IsSplit;
        if (split != _shownSplit)
        {
            _shownSplit = split;
            _right.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
            _splitter.Visibility = _right.Visibility;
            ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            ColumnDefinitions[0].MinWidth = split ? 120 : 0;
            ColumnDefinitions[2].Width = split ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            ColumnDefinitions[2].MinWidth = split ? 120 : 0;
            if (!split)
            {
                _activePane = _left;
                _right.ClearSelection();
            }
        }

        ShowCaptions();
    }

    private void ShowCaptions()
    {
        if (!_shownSplit)
        {
            _left.SetCaption(null, active: true);
            _right.SetCaption(null, active: false);
            return;
        }

        _left.SetCaption(Names(0), ReferenceEquals(_activePane, _left));
        _right.SetCaption(Names(1), ReferenceEquals(_activePane, _right), _alignSwitch);

        string Names(int side) => string.Join(", ", _sources.Where(s => s.Side == side).Select(s => s.Name));
    }

    private void OnView(LogDocument document, ViewSnapshot view)
    {
        View = view;
        bool any = view.Total > 0;
        _left.Show(view.Map, view.Provisional, view.Strip, view.Structured, any);
        if (view.Right is SideView right)
        {
            _right.Show(right.Map, view.Provisional, right.Strip, right.Structured, any);
        }
        else
        {
            _right.Show(null, provisional: false, [], structured: true, anyEntries: false);
        }

        string problem = string.Join("\n", view.Sources.Where(s => s.Error is not null).Select(s => $"Could not open {s.Path}\n{s.Error}"));
        _message.Text = problem;
        _message.Visibility = view.Shown == 0 && problem.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // A file's name is corrected to how it is written on disk once it has been opened.
        ShowCaptions();
        Changed?.Invoke();
    }
}
