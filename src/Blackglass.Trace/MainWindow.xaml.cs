using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Blackglass.Trace.Core;

namespace Blackglass.Trace;

public partial class MainWindow : Window
{
    private readonly Settings _settings;
    private readonly List<LogTabView> _tabs = [];
    private readonly DispatcherTimer _filterTimer;
    private LogTabView? _active;
    private bool _loadingFilterText;
    private LogTabView? _dragTab;
    private Point _dragStart;
    private bool _dragging;

    internal MainWindow(Settings settings, IReadOnlyList<string> pathsToOpen)
    {
        _settings = settings;
        InitializeComponent();

        // The quick filter waits for a pause in typing and is applied in the background. Nothing
        // here ever touches the text box itself, so the caret and focus stay exactly where they are.
        _filterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _filterTimer.Tick += (_, _) =>
        {
            _filterTimer.Stop();
            if (_active is not null)
            {
                _active.QuickFilter = FilterBox.Text;
                ApplyFilter(_active);
            }
        };

        // Escape closes whichever menu is open.
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && (MenuPopup.IsOpen || RecentPopup.IsOpen))
            {
                MenuPopup.IsOpen = false;
                RecentPopup.IsOpen = false;
                e.Handled = true;
            }
        };

        RestorePlacement();
        RefreshRecentLists();
        RebuildFilterList();
        ShowActiveTab();

        SourceInitialized += (_, _) => Theme.ApplyTitleBar(this);
        Loaded += (_, _) => OpenFiles(pathsToOpen, merge: false);
        Closing += (_, _) => SavePlacement();
        Closed += (_, _) =>
        {
            foreach (LogTabView tab in _tabs)
            {
                tab.Close();
            }
        };

        CommandBindings.Add(new CommandBinding(ApplicationCommands.Open, (_, _) => BrowseForFiles()));
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Find, (_, _) => FocusBox(FindBox)));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => FocusBox(FilterBox)), Key.E, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => _ = FindAsync(forward: true)), Key.F3, ModifierKeys.None));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => _ = FindAsync(forward: false)), Key.F3, ModifierKeys.Shift));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => MoveTab(_active, -1)), Key.PageUp, ModifierKeys.Control | ModifierKeys.Shift));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => MoveTab(_active, 1)), Key.PageDown, ModifierKeys.Control | ModifierKeys.Shift));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => CloseTab(_active)), Key.W, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => CycleTab(1)), Key.Tab, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => CycleTab(-1)), Key.Tab, ModifierKeys.Control | ModifierKeys.Shift));
    }

    private static string AppName => "Blackglass Trace";

    /// <summary>Opens files passed on by a later launch, and brings this window forward.</summary>
    internal void ReceiveFiles(string[] paths)
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        NativeMethods.BringToFront(this);
        OpenFiles(paths, merge: false);
    }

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
            // Dropping with Ctrl held adds the files to the current view instead of new tabs.
            OpenFiles(files, merge: (e.KeyStates & DragDropKeyStates.ControlKey) != 0);
        }
    }

    /// <summary>
    /// Opens files, each in its own tab or merged into the current one. A file that is already
    /// open is brought forward rather than opened a second time.
    /// </summary>
    private void OpenFiles(IReadOnlyList<string> paths, bool merge)
    {
        LogTabView? target = merge ? _active : null;
        foreach (string path in paths)
        {
            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
            {
                StatusText.Text = $"That path could not be opened: {ex.Message}";
                continue;
            }

            if (merge)
            {
                target ??= AddTab();
                target.AddFile(fullPath);
            }
            else
            {
                LogTabView? existing = _tabs.FirstOrDefault(t =>
                    t.Sources.Count == 1 && string.Equals(t.Sources[0].Path, fullPath, StringComparison.OrdinalIgnoreCase));
                if (existing is not null)
                {
                    target = existing;
                    continue;
                }

                target = AddTab();
                target.AddFile(fullPath);
            }

            _settings.AddRecent(fullPath);
        }

        if (target is not null)
        {
            _active = target;
            _settings.Save();
            RefreshRecentLists();
            ShowActiveTab();
        }
    }

    private LogTabView AddTab()
    {
        var tab = new LogTabView { Visibility = Visibility.Collapsed };
        tab.Changed += () => OnTabChanged(tab);
        tab.SelectionChanged += () =>
        {
            if (ReferenceEquals(tab, _active))
            {
                ShowDetails();
            }
        };
        _tabs.Add(tab);
        ViewHost.Children.Add(tab);
        ApplyFilter(tab);
        return tab;
    }

    private void CloseTab(LogTabView? tab)
    {
        if (tab is null)
        {
            return;
        }

        int index = _tabs.IndexOf(tab);
        _tabs.Remove(tab);
        ViewHost.Children.Remove(tab);
        tab.Close();
        if (ReferenceEquals(tab, _active))
        {
            _active = _tabs.Count == 0 ? null : _tabs[Math.Min(index, _tabs.Count - 1)];
        }

        ShowActiveTab();
    }

    private void CycleTab(int step)
    {
        if (_tabs.Count > 1 && _active is not null)
        {
            _active = _tabs[(_tabs.IndexOf(_active) + step + _tabs.Count) % _tabs.Count];
            ShowActiveTab();
        }
    }

    private void OnTabChanged(LogTabView tab)
    {
        // A file that could not be opened is dropped from the recent list, so it is not offered again.
        foreach (LogSource source in tab.Sources.Where(s => s.Error is not null))
        {
            if (_settings.RecentFiles.Contains(source.Path, StringComparer.OrdinalIgnoreCase))
            {
                _settings.RemoveRecent(source.Path);
                _settings.Save();
                RefreshRecentLists();
            }
        }

        RebuildTabStrip();
        if (ReferenceEquals(tab, _active))
        {
            RebuildFileList();
            ShowStatus();
        }
    }

    /// <summary>Brings the active tab's grid, files, filter and details onto the screen.</summary>
    private void ShowActiveTab()
    {
        foreach (LogTabView tab in _tabs)
        {
            tab.Visibility = ReferenceEquals(tab, _active) ? Visibility.Visible : Visibility.Collapsed;
        }

        EmptyState.Visibility = _active is null ? Visibility.Visible : Visibility.Collapsed;
        Title = _active is null ? AppName : $"{_active.Title} - {AppName}";

        _loadingFilterText = true;
        FilterBox.Text = _active?.QuickFilter ?? string.Empty;
        _loadingFilterText = false;

        RebuildTabStrip();
        RebuildFileList();
        ShowDetails();
        ShowStatus();
    }

    private void RebuildTabStrip()
    {
        TabStrip.Children.Clear();
        foreach (LogTabView tab in _tabs)
        {
            bool active = ReferenceEquals(tab, _active);
            var title = new TextBlock
            {
                Text = tab.Title,
                MaxWidth = 240,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 4, 0),
            };
            var close = new Button { Style = (Style)FindResource("GlyphButton"), Content = "✕", FontSize = 9, ToolTip = "Close tab (Ctrl+W)" };
            AutomationProperties.SetName(close, $"Close {tab.Title}");
            close.Click += (_, _) => CloseTab(tab);

            var content = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 4, 0) };
            content.Children.Add(title);
            content.Children.Add(close);

            var header = new Border
            {
                Child = content,
                Height = 24,
                BorderThickness = active ? new Thickness(0, 2, 1, 0) : new Thickness(0, 0, 1, 0),
                ToolTip = string.Join("\n", tab.Sources.Select(s => s.Path)),
            };
            header.SetResourceReference(Border.BackgroundProperty, active ? "TabActive" : "Surface");
            header.SetResourceReference(Border.BorderBrushProperty, active ? "Accent" : "Border");
            if (!active)
            {
                title.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
            }

            AutomationProperties.SetName(header, tab.Title);
            header.MouseLeftButtonDown += (_, e) =>
            {
                _active = tab;
                ShowActiveTab();
                _dragTab = tab;
                _dragStart = e.GetPosition(TabStrip);
            };
            header.MouseRightButtonUp += (_, e) =>
            {
                ShowTabMenu(tab);
                e.Handled = true;
            };
            header.MouseDown += (_, e) =>
            {
                if (e.ChangedButton == MouseButton.Middle)
                {
                    CloseTab(tab);
                }
            };
            TabStrip.Children.Add(header);
            if (active)
            {
                _ = Dispatcher.BeginInvoke(header.BringIntoView, DispatcherPriority.Loaded);
            }
        }
    }

    private void ShowTabMenu(LogTabView tab)
    {
        var items = new List<(string, Action)>();
        foreach (LogTabView other in _tabs.Where(t => !ReferenceEquals(t, tab)))
        {
            items.Add(($"Merge into {other.Title}", () => MergeTabs(tab, other)));
        }

        items.Add(("Close", () => CloseTab(tab)));
        if (_tabs.Count > 1)
        {
            items.Add(("Close other tabs", () =>
            {
                foreach (LogTabView other in _tabs.Where(t => !ReferenceEquals(t, tab)).ToList())
                {
                    CloseTab(other);
                }
            }));
        }

        ShowMenu(items);
    }

    /// <summary>Shows a small menu at the pointer.</summary>
    private void ShowMenu(List<(string Text, Action Run)> items)
    {
        MenuList.Items.Clear();
        foreach ((string text, Action run) in items)
        {
            var button = new Button
            {
                Style = (Style)FindResource("ListButton"),
                Content = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis },
            };
            AutomationProperties.SetName(button, text);
            button.Click += (_, _) =>
            {
                MenuPopup.IsOpen = false;
                run();
            };
            MenuList.Items.Add(button);
        }

        MenuPopup.IsOpen = true;
    }

    /// <summary>Moves every file of one tab into another, giving a single view merged by time.</summary>
    private void MergeTabs(LogTabView from, LogTabView into)
    {
        foreach (string path in from.Sources.Select(s => s.Path).ToList())
        {
            into.AddFile(path);
        }

        _active = into;
        CloseTab(from);
    }

    private void MoveTab(LogTabView? tab, int step)
    {
        if (tab is null)
        {
            return;
        }

        int index = _tabs.IndexOf(tab);
        int target = index + step;
        if (index >= 0 && target >= 0 && target < _tabs.Count)
        {
            _tabs.RemoveAt(index);
            _tabs.Insert(target, tab);
            RebuildTabStrip();
            TabStrip.UpdateLayout();
        }
    }

    /// <summary>Dragging a tab along the strip moves it past its neighbours.</summary>
    private void OnTabStripMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragTab is null || e.LeftButton != MouseButtonState.Pressed)
        {
            _dragTab = null;
            return;
        }

        double x = e.GetPosition(TabStrip).X;
        if (!_dragging)
        {
            if (Math.Abs(x - _dragStart.X) < 6)
            {
                return;
            }

            _dragging = true;
            TabStrip.CaptureMouse();
        }

        int index = _tabs.IndexOf(_dragTab);
        if (index < 0 || TabStrip.Children.Count != _tabs.Count)
        {
            return;
        }

        // Swap only once the pointer passes the middle of a neighbour, so tabs of different
        // widths do not flicker back and forth.
        if (index > 0 && x < Middle(index - 1))
        {
            MoveTab(_dragTab, -1);
        }
        else if (index < _tabs.Count - 1 && x > Middle(index + 1))
        {
            MoveTab(_dragTab, 1);
        }

        double Middle(int i)
        {
            var child = (FrameworkElement)TabStrip.Children[i];
            return child.TranslatePoint(default, TabStrip).X + (child.ActualWidth / 2);
        }
    }

    private void OnTabStripMouseUp(object sender, MouseButtonEventArgs e) => EndTabDrag();

    private void OnTabStripLostCapture(object sender, MouseEventArgs e)
    {
        _dragging = false;
        _dragTab = null;
    }

    private void EndTabDrag()
    {
        _dragTab = null;
        if (_dragging)
        {
            _dragging = false;
            TabStrip.ReleaseMouseCapture();
        }
    }

    /// <summary>Lists the active tab's files, each with a tick box to show or hide it in the view.</summary>
    private void RebuildFileList()
    {
        FileList.Children.Clear();
        LogTabView? tab = _active;
        if (tab is null)
        {
            return;
        }

        foreach (LogSource source in tab.Sources)
        {
            var box = new CheckBox { IsChecked = source.Visible };
            AutomationProperties.SetName(box, $"Show {source.Name}");
            box.Checked += (_, _) => tab.SetVisible(source, true);
            box.Unchecked += (_, _) => tab.SetVisible(source, false);

            var name = new TextBlock { Text = source.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
            if (source.Error is not null)
            {
                name.SetResourceReference(TextBlock.ForegroundProperty, "ErrorIcon");
            }

            var close = new Button { Style = (Style)FindResource("GlyphButton"), Content = "✕", FontSize = 9, ToolTip = "Close this file" };
            AutomationProperties.SetName(close, $"Close {source.Name}");
            close.Click += (_, _) =>
            {
                if (tab.Sources.Count <= 1)
                {
                    CloseTab(tab);
                }
                else
                {
                    tab.RemoveFile(source);
                }
            };

            Grid row = ListRow(box, name, close, source.Error is null ? source.Path : $"{source.Path}\n{source.Error}");
            if (tab.Sources.Count > 1)
            {
                row.MouseRightButtonUp += (_, e) =>
                {
                    ShowMenu([("Open in its own tab", () =>
                    {
                        tab.RemoveFile(source);
                        OpenFiles([source.Path], merge: false);
                    })]);
                    e.Handled = true;
                };
            }

            FileList.Children.Add(row);
        }
    }

    /// <summary>Lists the kept filters, each with a tick box, a show or hide switch and a remove button.</summary>
    private void RebuildFilterList()
    {
        FilterList.Children.Clear();
        foreach (SavedFilter filter in _settings.Filters)
        {
            var box = new CheckBox { IsChecked = filter.Enabled };
            AutomationProperties.SetName(box, $"Use filter {filter.Text}");
            RoutedEventHandler toggled = (_, _) =>
            {
                filter.Enabled = box.IsChecked == true;
                FiltersChanged();
            };
            box.Checked += toggled;
            box.Unchecked += toggled;

            var mode = new Button
            {
                Style = (Style)FindResource("GlyphButton"),
                Content = filter.Hide ? "Hide" : "Show",
                MinWidth = 38,
                ToolTip = filter.Hide
                    ? "Hides entries containing this text. Click to show only them instead."
                    : "Shows only entries containing this text. Click to hide them instead.",
            };
            mode.Click += (_, _) =>
            {
                filter.Hide = !filter.Hide;
                RebuildFilterList();
                FiltersChanged();
            };

            var text = new TextBlock { Text = filter.Text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) };

            var remove = new Button { Style = (Style)FindResource("GlyphButton"), Content = "✕", FontSize = 9, ToolTip = "Remove this filter" };
            AutomationProperties.SetName(remove, $"Remove filter {filter.Text}");
            remove.Click += (_, _) =>
            {
                _settings.Filters.Remove(filter);
                RebuildFilterList();
                FiltersChanged();
            };

            var middle = new DockPanel();
            DockPanel.SetDock(mode, Dock.Left);
            middle.Children.Add(mode);
            middle.Children.Add(text);
            FilterList.Children.Add(ListRow(box, middle, remove, filter.Text));
        }
    }

    private static Grid ListRow(UIElement left, UIElement middle, UIElement right, string toolTip)
    {
        var row = new Grid { Height = 22, ToolTip = toolTip, Background = Brushes.Transparent };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(middle, 1);
        Grid.SetColumn(right, 2);
        row.Children.Add(left);
        row.Children.Add(middle);
        row.Children.Add(right);
        return row;
    }

    private void FiltersChanged()
    {
        _settings.Save();
        foreach (LogTabView tab in _tabs)
        {
            ApplyFilter(tab);
        }
    }

    /// <summary>Combines a tab's quick filter with the ticked filters in the list.</summary>
    private void ApplyFilter(LogTabView tab)
    {
        List<SavedFilter> enabled = [.. _settings.Filters.Where(f => f.Enabled)];
        tab.SetFilter(new LogFilter(
            all: [tab.QuickFilter],
            any: enabled.Where(f => !f.Hide).Select(f => f.Text),
            none: enabled.Where(f => f.Hide).Select(f => f.Text)));
    }

    private void ShowDetails()
    {
        LogTabView? tab = _active;
        LogRow? row = tab?.SelectedRow;
        if (tab is not null && row is not null)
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

            if (tab.Sources.Count > 1)
            {
                meta.Add($"File: {row.Source.Name}");
            }

            DetailsMeta.Text = string.Join("     ", meta);
            DetailsMeta.Visibility = meta.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            DetailsText.Text = entry.Message;
        }
        else if (tab is not null && tab.SelectedCount > 1)
        {
            DetailsMeta.Text = string.Create(CultureInfo.CurrentCulture, $"{tab.SelectedCount:N0} entries selected");
            DetailsMeta.Visibility = Visibility.Visible;
            DetailsText.Text = string.Empty;
        }
        else
        {
            DetailsMeta.Text = string.Empty;
            DetailsMeta.Visibility = Visibility.Collapsed;
            DetailsText.Text = string.Empty;
        }
    }

    private void ShowStatus()
    {
        ViewSnapshot? view = _active?.View;
        if (_active is null)
        {
            StatusText.Text = string.Empty;
        }
        else if (view is null)
        {
            StatusText.Text = "Opening...";
        }
        else
        {
            string files = _active.Sources.Count == 1 ? "1 file" : string.Create(CultureInfo.CurrentCulture, $"{_active.Sources.Count} files");
            string entries = view.Filtered || view.Count != view.Total
                ? string.Create(CultureInfo.CurrentCulture, $"{view.Count:N0} of {view.Total:N0} entries shown")
                : string.Create(CultureInfo.CurrentCulture, $"{view.Total:N0} entries");
            StatusText.Text = $"{files}     {entries}{(view.Scanning ? "     Working..." : string.Empty)}";
        }
    }

    private static void FocusBox(TextBox box)
    {
        box.Focus();
        box.SelectAll();
    }

    private async Task FindAsync(bool forward)
    {
        LogTabView? tab = _active;
        string text = FindBox.Text;
        if (tab is null || text.Length == 0)
        {
            return;
        }

        bool found = await tab.FindAsync(text, forward);
        if (!found && ReferenceEquals(tab, _active))
        {
            StatusText.Text = $"\"{text}\" was not found";
        }
        else if (found)
        {
            ShowStatus();
        }
    }

    private void OnFindTextChanged(object sender, TextChangedEventArgs e) =>
        FindHint.Visibility = FindBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void OnFindKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _ = FindAsync(forward: Keyboard.Modifiers != ModifierKeys.Shift);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _active?.FocusList();
            e.Handled = true;
        }
    }

    private void OnFilterTextChanged(object sender, TextChangedEventArgs e)
    {
        FilterHint.Visibility = FilterBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!_loadingFilterText)
        {
            _filterTimer.Stop();
            _filterTimer.Start();
        }
    }

    private void OnFilterKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && FilterBox.Text.Length > 0)
        {
            FilterBox.Clear();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            AddQuickFilterToList();
            e.Handled = true;
        }
    }

    private void OnAddFilterClick(object sender, RoutedEventArgs e) => AddQuickFilterToList();

    /// <summary>Moves the quick filter into the list, where it stays until it is removed.</summary>
    private void AddQuickFilterToList()
    {
        string text = FilterBox.Text.Trim();
        if (text.Length == 0)
        {
            return;
        }

        SavedFilter? existing = _settings.Filters.FirstOrDefault(f => string.Equals(f.Text, text, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            _settings.Filters.Add(new SavedFilter { Text = text });
        }
        else
        {
            existing.Enabled = true;
        }

        _filterTimer.Stop();
        _loadingFilterText = true;
        FilterBox.Clear();
        _loadingFilterText = false;
        if (_active is not null)
        {
            _active.QuickFilter = string.Empty;
        }

        RebuildFilterList();
        FiltersChanged();
    }

    private void OnOpenClick(object sender, RoutedEventArgs e) => BrowseForFiles();

    private void BrowseForFiles()
    {
        (string[] Files, bool Merge)? choice = OpenLogDialog.Show(
            this,
            _active is null ? "Merge the selected files into one view" : "Merge into the current view");
        if (choice is not null)
        {
            OpenFiles(choice.Value.Files, choice.Value.Merge);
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
                };
                AutomationProperties.SetName(button, path);
                button.Click += (_, _) =>
                {
                    RecentPopup.IsOpen = false;
                    OpenFiles([path], merge: false);
                };
                list.Items.Add(button);
            }
        }
    }

    private void RestorePlacement()
    {
        Width = _settings.Width;
        Height = _settings.Height;
        DetailsRow.Height = new GridLength(_settings.DetailsHeight);
        SideColumn.Width = new GridLength(_settings.SidePaneWidth);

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
        _settings.SidePaneWidth = SideColumn.ActualWidth;
        _settings.Save();
    }

    private sealed class RelayCommand(Action action) : ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter) => action();
    }
}
