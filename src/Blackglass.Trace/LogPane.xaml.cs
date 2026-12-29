using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Blackglass.Trace;

/// <summary>
/// A grid of log entries. A tab has one, or two when its logs are shown side by side.
/// </summary>
public partial class LogPane : UserControl
{
    private const int MaxRowsToCopy = 50_000;

    private readonly RowList _rows = new();
    private ScrollViewer? _scrollViewer;
    private bool _firstView = true;
    private bool _structuredLayout = true;

    public LogPane()
    {
        InitializeComponent();
        List.ItemsSource = _rows;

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
                Activated?.Invoke();
                Select(Math.Min(_rows.Count - 1, (int)(position * _rows.Count)));
            }
        };

        List.PreviewMouseDown += (_, _) => Activated?.Invoke();
        List.GotKeyboardFocus += (_, _) => Activated?.Invoke();
        List.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            if (e.VerticalChange != 0)
            {
                Scrolled?.Invoke(e.VerticalOffset);
            }
        }));
    }

    /// <summary>Raised when the selection changes.</summary>
    internal event Action? SelectionChanged;

    /// <summary>Raised when a row is right-clicked.</summary>
    /// <summary>Raised with the entry that was right-clicked, or with nothing when several are selected.</summary>
    internal event Action<LogRow?>? RowMenuRequested;

    /// <summary>Raised when the pane is clicked or given the keyboard.</summary>
    internal event Action? Activated;

    /// <summary>Raised with the new position when the pane is scrolled up or down.</summary>
    internal event Action<double>? Scrolled;

    /// <summary>Which entry each row shows.</summary>
    internal ViewMap? Map { get; private set; }

    internal int Count => _rows.Count;

    internal int SelectedIndex => List.SelectedIndex;

    /// <summary>The selected entry, when exactly one is selected.</summary>
    internal LogRow? SelectedRow => List.SelectedItems.Count == 1 && List.SelectedItem is LogRow { IsGap: false } row ? row : null;

    /// <summary>How many entries are selected, not counting gaps.</summary>
    internal int SelectedCount
    {
        get
        {
            int count = List.SelectedItems.Count;
            return count is 0 or > MaxRowsToCopy ? count : List.SelectedItems.OfType<LogRow>().Count(r => !r.IsGap);
        }
    }

    /// <summary>Shows a line above the grid saying which files the pane holds, or removes it.</summary>
    internal void SetCaption(string? text, bool active, object? extra = null)
    {
        CaptionBar.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        CaptionText.Text = text ?? string.Empty;
        CaptionText.ToolTip = text;
        CaptionText.SetResourceReference(TextBlock.ForegroundProperty, active ? "Text" : "TextDim");
        CaptionExtra.Content = extra;
    }

    /// <summary>Shows a new set of rows, keeping the selection and following the end of the log.</summary>
    internal void Show(ViewMap? map, bool provisional, byte[] strip, bool structured, bool anyEntries)
    {
        LogRow? selected = SelectedRow;
        bool wasAtEnd = _firstView || IsScrolledToEnd();
        int oldCount = _rows.Count;

        Map = map;
        SetStructuredLayout(structured || map is null || map.Count == 0);
        bool rowsMoved = _rows.Apply(map, provisional);
        Strip.Show(strip);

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

        if (anyEntries)
        {
            _firstView = false;
        }
    }

    internal void FocusList() => List.Focus();

    internal void ClearSelection() => List.UnselectAll();

    /// <summary>Selects a row and brings it into view.</summary>
    internal void Select(int index)
    {
        List.SelectedIndex = index;
        List.ScrollIntoView(List.SelectedItem);
    }

    /// <summary>Scrolls to a position reported by another pane's <see cref="Scrolled"/>.</summary>
    internal void ScrollTo(double offset)
    {
        _scrollViewer ??= FindDescendant<ScrollViewer>(List);
        if (_scrollViewer is not null && _scrollViewer.VerticalOffset != offset)
        {
            _scrollViewer.ScrollToVerticalOffset(offset);
        }
    }

    /// <summary>Copies the selected entries, one to a line: each with its time and component, or its text alone.</summary>
    internal void CopySelection(bool textOnly = false)
    {
        if (List.SelectedItems.Count == 0 || List.SelectedItems.Count > MaxRowsToCopy)
        {
            return;
        }

        var text = new StringBuilder();
        foreach (LogRow row in List.SelectedItems.OfType<LogRow>().Where(r => !r.IsGap).OrderBy(r => r.ViewIndex))
        {
            if (!textOnly && row.Time.Length > 0)
            {
                text.Append(row.Time).Append('\t');
            }

            if (!textOnly && row.Component.Length > 0)
            {
                text.Append(row.Component).Append('\t');
            }

            text.Append(row.Entry.Message).Append("\r\n");
        }

        if (text.Length == 0)
        {
            return;
        }

        // The line break goes between entries, not after the last one.
        text.Length -= 2;
        if (text.Length == 0)
        {
            return;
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
        if (e.Key == Key.C && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            CopySelection(textOnly: true);
            e.Handled = true;
            return;
        }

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
        // Right-clicking a row outside the selection selects it first, so the menu is about the row
        // under the pointer. Right-clicking inside a selection of several keeps them all selected.
        if (e.OriginalSource is not DependencyObject source || ItemsControl.ContainerFromElement(List, source) is not ListViewItem)
        {
            return;
        }

        if (SelectedRow is LogRow row)
        {
            RowMenuRequested?.Invoke(row);
            e.Handled = true;
        }
        else if (List.SelectedItems.Count > 1 && SelectedCount > 0)
        {
            RowMenuRequested?.Invoke(null);
            e.Handled = true;
        }
    }
}
