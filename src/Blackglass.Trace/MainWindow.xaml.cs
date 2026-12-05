using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Blackglass.Trace.Core;
using Microsoft.Win32;

namespace Blackglass.Trace;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "The open document is disposed when the window closes.")]
public partial class MainWindow : Window
{
    private const int MaxRowsToCopy = 50_000;

    private readonly Settings _settings;
    private readonly RowList _rows = new();
    private readonly DispatcherTimer _filterTimer;
    private readonly List<GridViewColumn> _detailColumns;
    private LogDocument? _document;
    private ScrollViewer? _scrollViewer;
    private bool _firstView;
    private bool _structuredLayout = true;

    internal MainWindow(Settings settings, string? pathToOpen)
    {
        _settings = settings;
        InitializeComponent();

        _detailColumns = [ComponentColumn, TimeColumn, ThreadColumn];
        List.ItemsSource = _rows;

        // The filter waits for a pause in typing, and is applied in the background. Nothing here
        // ever touches the text box itself, so the caret and focus stay exactly where they are.
        _filterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _filterTimer.Tick += (_, _) =>
        {
            _filterTimer.Stop();
            _document?.SetFilter(FilterBox.Text);
        };

        List.SizeChanged += (_, _) => FitTextColumn();
        foreach (GridViewColumn column in _detailColumns)
        {
            System.ComponentModel.DependencyPropertyDescriptor
                .FromProperty(GridViewColumn.WidthProperty, typeof(GridViewColumn))
                .AddValueChanged(column, (_, _) => FitTextColumn());
        }

        RestorePlacement();
        RefreshRecentLists();
        ShowEmptyState(null);

        SourceInitialized += (_, _) => Theme.ApplyTitleBar(this);
        Loaded += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(pathToOpen))
            {
                OpenFile(pathToOpen);
            }
        };
        Closing += (_, _) => SavePlacement();
        Closed += (_, _) => _document?.Dispose();

        CommandBindings.Add(new CommandBinding(ApplicationCommands.Open, (_, _) => BrowseForFile()));
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Find, (_, _) =>
        {
            FilterBox.Focus();
            FilterBox.SelectAll();
        }));
    }

    private static string AppName => "Blackglass Trace";

    protected override void OnDragOver(DragEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    protected override void OnDrop(DragEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
        {
            OpenFile(files[0]);
        }
    }

    private void OpenFile(string path)
    {
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            ShowEmptyState($"That path could not be opened: {ex.Message}");
            return;
        }

        // Opening the log that is already open does nothing, however it was asked for.
        if (_document is not null && string.Equals(_document.Path, fullPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _document?.Dispose();
        _rows.Apply(null);
        _firstView = true;
        ClearDetails();
        EmptyState.Visibility = Visibility.Collapsed;
        Title = $"{Path.GetFileName(fullPath)} - {AppName}";
        StatusText.Text = "Opening...";

        _document = new LogDocument(fullPath, FilterBox.Text, Dispatcher, OnView, OnOpenFailed);

        _settings.AddRecent(fullPath);
        _settings.Save();
        RefreshRecentLists();
    }

    private void OnOpenFailed(LogDocument document, string message)
    {
        if (!ReferenceEquals(document, _document))
        {
            return;
        }

        _document.Dispose();
        _document = null;
        _settings.RemoveRecent(document.Path);
        _settings.Save();
        RefreshRecentLists();
        ShowEmptyState($"Could not open {document.Path}\n{message}");
    }

    private void OnView(LogDocument document, ViewSnapshot view)
    {
        if (!ReferenceEquals(document, _document))
        {
            return;
        }

        int selectedEntry = List.SelectedItems.Count == 1 && List.SelectedItem is LogRow selected ? selected.Index : -1;
        bool wasAtEnd = _firstView || IsScrolledToEnd();
        int oldCount = _rows.Count;

        SetStructuredLayout(view.Structured);
        bool rowsMoved = _rows.Apply(view);

        if (rowsMoved && selectedEntry >= 0)
        {
            int index = _rows.ViewIndexOfEntry(selectedEntry);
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

        if (view.Total > 0 || !view.Scanning)
        {
            _firstView = false;
        }

        StatusText.Text = view.Matches is null
            ? string.Create(CultureInfo.CurrentCulture, $"{view.Total:N0} entries")
            : string.Create(CultureInfo.CurrentCulture, $"{view.Count:N0} of {view.Total:N0} entries{(view.Scanning ? "..." : string.Empty)}");
    }

    /// <summary>
    /// A plain text log has no component, time or thread, so those columns are removed rather
    /// than shown empty, and the text gets the full width.
    /// </summary>
    private void SetStructuredLayout(bool structured)
    {
        if (structured == _structuredLayout)
        {
            return;
        }

        _structuredLayout = structured;
        foreach (GridViewColumn column in _detailColumns)
        {
            if (structured && !Columns.Columns.Contains(column))
            {
                Columns.Columns.Add(column);
            }
            else if (!structured)
            {
                Columns.Columns.Remove(column);
            }
        }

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

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        int count = List.SelectedItems.Count;
        if (count == 1 && List.SelectedItem is LogRow row)
        {
            LogEntry entry = row.Entry;
            var meta = new List<string>();
            if (row.Time.Length > 0)
            {
                meta.Add(row.Time);
            }

            if (entry.Component.Length > 0)
            {
                meta.Add($"Component: {entry.Component}");
            }

            if (entry.Thread.Length > 0)
            {
                meta.Add($"Thread: {entry.Thread}");
            }

            if (entry.SourceFile.Length > 0)
            {
                meta.Add($"Source: {entry.SourceFile}");
            }

            DetailsMeta.Text = string.Join("     ", meta);
            DetailsMeta.Visibility = meta.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            DetailsText.Text = entry.Message;
        }
        else if (count > 1)
        {
            DetailsMeta.Text = string.Create(CultureInfo.CurrentCulture, $"{count:N0} entries selected");
            DetailsMeta.Visibility = Visibility.Visible;
            DetailsText.Text = string.Empty;
        }
        else
        {
            ClearDetails();
        }
    }

    private void ClearDetails()
    {
        DetailsMeta.Text = string.Empty;
        DetailsMeta.Visibility = Visibility.Collapsed;
        DetailsText.Text = string.Empty;
    }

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

    private void CopySelection()
    {
        if (List.SelectedItems.Count == 0 || List.SelectedItems.Count > MaxRowsToCopy)
        {
            return;
        }

        var rows = List.SelectedItems.OfType<LogRow>().OrderBy(r => r.Index).ToList();
        var text = new StringBuilder();
        foreach (LogRow row in rows)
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

    private void OnFilterTextChanged(object sender, TextChangedEventArgs e)
    {
        FilterHint.Visibility = FilterBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _filterTimer.Stop();
        _filterTimer.Start();
    }

    private void OnFilterKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && FilterBox.Text.Length > 0)
        {
            FilterBox.Clear();
            e.Handled = true;
        }
    }

    private void OnOpenClick(object sender, RoutedEventArgs e) => BrowseForFile();

    private void BrowseForFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open log file",
            Filter = "Log files (*.log;*.lo_;*.txt)|*.log;*.lo_;*.txt|All files (*.*)|*.*",
            CheckFileExists = true,
        };

        if (dialog.ShowDialog(this) == true)
        {
            OpenFile(dialog.FileName);
        }
    }

    private void OnRecentClick(object sender, RoutedEventArgs e) => RecentPopup.IsOpen = !RecentPopup.IsOpen;

    private void RefreshRecentLists()
    {
        bool any = _settings.RecentFiles.Count > 0;
        RecentButton.IsEnabled = any;
        EmptyRecentHeading.Visibility = any ? Visibility.Visible : Visibility.Collapsed;

        foreach (ItemsControl list in new[] { RecentPopupList, EmptyRecentList })
        {
            list.Items.Clear();
            foreach (string path in _settings.RecentFiles)
            {
                var button = new Button
                {
                    Style = (Style)FindResource("ListButton"),
                    Content = new TextBlock { Text = path, TextTrimming = TextTrimming.CharacterEllipsis },
                    ToolTip = path,
                    Tag = path,
                };
                System.Windows.Automation.AutomationProperties.SetName(button, path);
                button.Click += (_, _) =>
                {
                    RecentPopup.IsOpen = false;
                    OpenFile(path);
                };
                list.Items.Add(button);
            }
        }
    }

    private void ShowEmptyState(string? message)
    {
        Title = AppName;
        StatusText.Text = string.Empty;
        EmptyMessage.Text = message ?? "Open a log file, or drop one here.";
        EmptyState.Visibility = Visibility.Visible;
    }

    private void RestorePlacement()
    {
        Width = _settings.Width;
        Height = _settings.Height;
        DetailsRow.Height = new GridLength(_settings.DetailsHeight);

        // Only restore a position that is still on a screen: a monitor may have been unplugged.
        if (_settings.Left is double left && _settings.Top is double top &&
            left + 100 < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth &&
            left + Width - 100 > SystemParameters.VirtualScreenLeft &&
            top + 40 < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight &&
            top >= SystemParameters.VirtualScreenTop)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = left;
            Top = top;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        if (_settings.Maximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    private void SavePlacement()
    {
        Rect bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (!bounds.IsEmpty)
        {
            _settings.Left = bounds.Left;
            _settings.Top = bounds.Top;
            _settings.Width = bounds.Width;
            _settings.Height = bounds.Height;
        }

        _settings.Maximized = WindowState == WindowState.Maximized;
        _settings.DetailsHeight = DetailsRow.ActualHeight;
        _settings.Save();
    }
}
