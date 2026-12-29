using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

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
    private double _dragX;
    private LogTabView? _mergeTarget;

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

        // Pressing or letting go of Ctrl part-way through dragging a tab switches between
        // moving it and merging it, and Escape abandons the drag.
        PreviewKeyUp += (_, e) => OnDragKey(e);
        PreviewKeyDown += (_, e) =>
        {
            OnDragKey(e);
            if (e.Key == Key.Escape && RecentPopup.IsOpen)
            {
                RecentPopup.IsOpen = false;
                e.Handled = true;
            }
        };

        ShowVersion();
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
        InputBindings.Add(new KeyBinding(new RelayCommand(() => CloseTabs(_tabs)), Key.W, ModifierKeys.Control | ModifierKeys.Shift));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => CycleTab(1)), Key.Tab, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => CycleTab(-1)), Key.Tab, ModifierKeys.Control | ModifierKeys.Shift));
    }

    private static string AppName => "Blackglass Trace";

    /// <summary>Puts the version at the end of the status bar, with the full build detail in its tooltip.</summary>
    private void ShowVersion()
    {
        string full = System.Reflection.Assembly.GetExecutingAssembly()
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion ?? string.Empty;
        string[] parts = full.Split('+', 2);
        if (parts[0].Length == 0)
        {
            return;
        }

        VersionText.Text = "v" + parts[0];
        AutomationProperties.SetName(VersionText, $"Version {parts[0]}");
        VersionText.ToolTip = parts.Length > 1 && parts[1].Length >= 7
            ? $"{AppName} {parts[0]}\nBuilt from {parts[1][..7]}\ngithub.com/blackglass-software/trace"
            : $"{AppName} {parts[0]}\ngithub.com/blackglass-software/trace";
    }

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
            // Dropping with Ctrl held adds the files to the current tab instead of new tabs.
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
                fullPath = System.IO.Path.GetFullPath(path);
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
        var tab = new LogTabView { Visibility = Visibility.Collapsed, Aligned = _settings.AlignByTime };
        tab.AlignChanged += aligned =>
        {
            // The last choice is what the next side-by-side tab starts with.
            _settings.AlignByTime = aligned;
            _settings.Save();
        };
        tab.Changed += () => OnTabChanged(tab);
        tab.SelectionChanged += () =>
        {
            if (ReferenceEquals(tab, _active))
            {
                ShowDetails();
            }
        };
        tab.RowMenuRequested += row => ShowRowMenu(tab, row);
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
            // The tab's name changes when files join, leave or change sides.
            Title = $"{tab.Title} - {AppName}";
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
        RebuildFilterList();
        RebuildSeverityToggles();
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
            if (ReferenceEquals(tab, _mergeTarget))
            {
                // The tab that a Ctrl+drag would merge into, if the button were let go now.
                header.BorderThickness = new Thickness(2);
                header.SetResourceReference(Border.BackgroundProperty, "RowSelected");
                header.SetResourceReference(Border.BorderBrushProperty, "Accent");
            }
            else if (_mergeTarget is not null && ReferenceEquals(tab, _dragTab))
            {
                header.Opacity = 0.5;
            }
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
                // The menu is about the tab that was clicked, so bring that tab forward first.
                if (!ReferenceEquals(tab, _active))
                {
                    _active = tab;
                    ShowActiveTab();
                }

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
        int index = _tabs.IndexOf(tab);
        List<LogTabView> others = [.. _tabs.Where(t => !ReferenceEquals(t, tab))];

        var items = new List<Control>
        {
            MenuEntry("Close", () => CloseTab(tab)),
            Submenu(
                "Close multiple",
                true,
                MenuEntry("Close other tabs", () => CloseTabs(others)),
                MenuEntry("Close all to the left", () => CloseTabs(_tabs.Take(index)), index > 0),
                MenuEntry("Close all to the right", () => CloseTabs(_tabs.Skip(index + 1)), index < _tabs.Count - 1),
                MenuEntry("Close all tabs", () => CloseTabs(_tabs))),
            new Separator(),
            Submenu("Merge into", others.Count > 0, [.. others.Select(other => MenuEntry(other.Title, () => MergeTabs(tab, other)))]),
            Submenu("Side by side with", others.Count > 0, [.. others.Select(other => MenuEntry(other.Title, () => ShowSideBySide(tab, other)))]),
        };

        if (tab.IsSplit)
        {
            items.Add(MenuEntry("Merge the two sides", tab.MergeSides));
        }

        if (tab.Sources.Count > 1)
        {
            items.Add(MenuEntry("Split into separate tabs", () => SplitTab(tab)));
        }

        if (tab.Sources.Count > 0)
        {
            items.Add(new Separator());
            items.Add(MenuEntry(tab.Sources.Count > 1 ? "Copy paths" : "Copy path", () => CopyText(string.Join(Environment.NewLine, tab.Sources.Select(s => s.Path)))));
            items.Add(MenuEntry("Show in Explorer", () => ShowInExplorer(tab.Sources[0].Path)));
        }

        ShowMenu(items);
    }

    /// <summary>Undoes a merge: every file but the first moves out to a tab of its own.</summary>
    private void SplitTab(LogTabView tab)
    {
        foreach (LogSource source in tab.Sources.Skip(1).ToList())
        {
            tab.RemoveFile(source);
            OpenFiles([source.Path], merge: false);
        }

        _active = tab;
        ShowActiveTab();
    }

    private void CloseTabs(IEnumerable<LogTabView> tabs)
    {
        foreach (LogTabView tab in tabs.ToList())
        {
            CloseTab(tab);
        }
    }

    /// <summary>Opens the file's folder in Explorer with the file selected.</summary>
    private void ShowInExplorer(string path)
    {
        try
        {
            using var explorer = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{path}\"",
                UseShellExecute = false,
            });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or System.IO.IOException)
        {
            StatusText.Text = $"Explorer could not be opened: {ex.Message}";
        }
    }

    private static void CopyText(string text)
    {
        try
        {
            Clipboard.SetText(text);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Another application is holding the clipboard open. Nothing useful to do about it.
        }
    }

    /// <summary>Shows a menu at the pointer.</summary>
    private void ShowMenu(IEnumerable<Control> items)
    {
        var menu = new ContextMenu { PlacementTarget = this, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        foreach (Control item in items)
        {
            menu.Items.Add(item);
        }

        menu.IsOpen = true;
    }

    private static MenuItem MenuEntry(string text, Action run, bool enabled = true, string shortcut = "")
    {
        var item = new MenuItem { Header = MenuText(text), IsEnabled = enabled, InputGestureText = shortcut };
        AutomationProperties.SetName(item, text);
        item.Click += (_, _) => run();
        return item;
    }

    /// <summary>A menu item that opens further items beside it.</summary>
    private static MenuItem Submenu(string text, bool enabled, params MenuItem[] children)
    {
        var item = new MenuItem { Header = MenuText(text), IsEnabled = enabled };
        AutomationProperties.SetName(item, text);
        foreach (MenuItem child in children)
        {
            item.Items.Add(child);
        }

        return item;
    }

    // Long file names are cut short with an ellipsis so a menu never grows wider than is useful.
    private static TextBlock MenuText(string text) =>
        new() { Text = text, MaxWidth = 420, TextTrimming = TextTrimming.CharacterEllipsis };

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

    /// <summary>
    /// Brings another tab's files into this one as a second pane on the right, so the two can
    /// be read next to each other.
    /// </summary>
    private void ShowSideBySide(LogTabView tab, LogTabView beside)
    {
        foreach (string path in beside.Sources.Select(s => s.Path).ToList())
        {
            tab.AddFile(path, side: 1);
        }

        _active = tab;
        CloseTab(beside);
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

        Point position = e.GetPosition(TabStrip);
        if (!_dragging)
        {
            if (Math.Abs(position.X - _dragStart.X) < 6)
            {
                return;
            }

            _dragging = true;
            TabStrip.CaptureMouse();
        }

        // Well above or below the strip counts as an empty spot: nothing to merge into.
        _dragX = position.Y < -20 || position.Y > TabStrip.ActualHeight + 20 ? double.NaN : position.X;
        UpdateTabDrag();
    }

    /// <summary>
    /// Moves the dragged tab past its neighbours, or with Ctrl held marks the tab under the
    /// pointer as the one it will be merged into.
    /// </summary>
    private void UpdateTabDrag()
    {
        if (!_dragging || _dragTab is null || TabStrip.Children.Count != _tabs.Count)
        {
            return;
        }

        double x = _dragX;
        bool merge = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        LogTabView? target = null;
        if (merge && !double.IsNaN(x))
        {
            for (int i = 0; i < _tabs.Count; i++)
            {
                var child = (FrameworkElement)TabStrip.Children[i];
                double left = child.TranslatePoint(default, TabStrip).X;
                if (x >= left && x < left + child.ActualWidth && !ReferenceEquals(_tabs[i], _dragTab))
                {
                    target = _tabs[i];
                }
            }
        }

        if (!ReferenceEquals(target, _mergeTarget))
        {
            _mergeTarget = target;
            RebuildTabStrip();
            TabStrip.UpdateLayout();
            if (target is null)
            {
                ShowStatus();
            }
            else
            {
                StatusText.Text = $"Let go to merge {_dragTab.Title} into {target.Title}";
            }
        }

        if (merge || double.IsNaN(x))
        {
            return;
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

    private void OnTabStripMouseUp(object sender, MouseButtonEventArgs e) => EndTabDrag(merge: true);

    private void OnTabStripLostCapture(object sender, MouseEventArgs e) => EndTabDrag(merge: false);

    private void OnDragKey(KeyEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            EndTabDrag(merge: false);
            e.Handled = true;
        }
        else if (e.Key is Key.LeftCtrl or Key.RightCtrl)
        {
            _ = Dispatcher.BeginInvoke(UpdateTabDrag);
        }
    }

    private void EndTabDrag(bool merge)
    {
        LogTabView? from = _dragTab;
        LogTabView? into = _mergeTarget;
        bool wasDragging = _dragging;
        _dragTab = null;
        _mergeTarget = null;
        _dragging = false;
        if (wasDragging)
        {
            TabStrip.ReleaseMouseCapture();
        }

        if (merge && wasDragging && from is not null && into is not null && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            MergeTabs(from, into);
        }
        else if (into is not null)
        {
            RebuildTabStrip();
            ShowStatus();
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

        // In a side-by-side tab the files are listed under the side they are on.
        bool split = tab.IsSplit;
        int headed = -1;
        foreach (LogSource source in split ? [.. tab.Sources.OrderBy(s => s.Side)] : tab.Sources)
        {
            if (split && source.Side != headed)
            {
                headed = source.Side;
                var heading = new TextBlock { Text = headed == 0 ? "Left" : "Right", Margin = new Thickness(4, headed == 0 ? 0 : 6, 0, 2), FontSize = 11 };
                heading.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
                FileList.Children.Add(heading);
            }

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
            row.MouseRightButtonUp += (_, e) =>
            {
                var items = new List<Control>();
                if (tab.Sources.Count > 1)
                {
                    items.Add(MenuEntry("Move to its own tab", () =>
                    {
                        tab.RemoveFile(source);
                        OpenFiles([source.Path], merge: false);
                    }));
                    items.Add(source.Side == 0
                        ? MenuEntry("Show on the right", () => tab.SetSide(source, 1))
                        : MenuEntry("Show on the left", () => tab.SetSide(source, 0)));
                    items.Add(new Separator());
                }

                items.Add(MenuEntry("Copy path", () => CopyText(source.Path)));
                items.Add(MenuEntry("Show in Explorer", () => ShowInExplorer(source.Path)));
                ShowMenu(items);
                e.Handled = true;
            };


            FileList.Children.Add(row);
        }
    }

    /// <summary>Lists the kept filters, each with a tick box, a show or hide switch and a remove button.</summary>
    private void RebuildFilterList()
    {
        FilterList.Children.Clear();

        // A time range belongs to the tab it was set in, and is not remembered.
        if (_active is LogTabView tab)
        {
            AddTimeRow(tab, "After", tab.From, () => tab.From = null);
            AddTimeRow(tab, "Before", tab.To, () => tab.To = null);
        }

        foreach (SavedFilter filter in _settings.Filters)
        {
            string label = Describe(filter);
            var box = new CheckBox { IsChecked = filter.Enabled };
            AutomationProperties.SetName(box, $"Use filter {label}");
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

            var text = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) };

            var remove = new Button { Style = (Style)FindResource("GlyphButton"), Content = "✕", FontSize = 9, ToolTip = "Remove this filter" };
            AutomationProperties.SetName(remove, $"Remove filter {label}");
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
            FilterList.Children.Add(ListRow(box, middle, remove, label));
        }
    }

    private static string Describe(SavedFilter filter) => filter.Field switch
    {
        FilterField.Component => $"Component: {filter.Text}",
        FilterField.Thread => $"Thread: {filter.Text}",
        _ => filter.Text,
    };

    private void AddTimeRow(LogTabView tab, string label, DateTime? time, Action clear)
    {
        if (time is not DateTime value)
        {
            return;
        }

        string text = string.Create(CultureInfo.CurrentCulture, $"{label} {value:d} {value:HH:mm:ss.fff}");
        var name = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(22, 0, 0, 0) };
        var remove = new Button { Style = (Style)FindResource("GlyphButton"), Content = "✕", FontSize = 9, ToolTip = "Remove this time limit" };
        AutomationProperties.SetName(remove, $"Remove {text}");
        remove.Click += (_, _) =>
        {
            clear();
            ApplyFilter(tab);
            RebuildFilterList();
        };
        FilterList.Children.Add(ListRow(new Border(), name, remove, text));
    }

    /// <summary>Three switches beside the Filters heading: information, warnings and errors.</summary>
    private void RebuildSeverityToggles()
    {
        SeverityToggles.Children.Clear();
        LogTabView? tab = _active;
        if (tab is null)
        {
            return;
        }

        foreach ((LogSeverity severity, string name) in new[] { (LogSeverity.Info, "information"), (LogSeverity.Warning, "warnings"), (LogSeverity.Error, "errors") })
        {
            int bit = 1 << (int)severity;
            bool on = (tab.Severities & bit) != 0;
            var button = new Button
            {
                Style = (Style)FindResource("GlyphButton"),
                Content = SeverityIcon(severity),
                Padding = new Thickness(4, 0, 4, 0),
                Opacity = on ? 1 : 0.3,
                ToolTip = on ? $"Showing {name}. Click to hide." : $"Hiding {name}. Click to show.",
            };
            AutomationProperties.SetName(button, $"{(on ? "Hide" : "Show")} {name}");
            button.Click += (_, _) =>
            {
                tab.Severities ^= bit;
                ApplyFilter(tab);
                RebuildSeverityToggles();
            };
            SeverityToggles.Children.Add(button);
        }
    }

    private static Grid SeverityIcon(LogSeverity severity)
    {
        var icon = new Grid { Width = 13, Height = 13 };
        var glyph = new TextBlock
        {
            FontSize = severity == LogSeverity.Error ? 7.5 : 9.5,
            FontWeight = FontWeights.Bold,
            Foreground = severity == LogSeverity.Warning ? Brushes.Black : Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, severity == LogSeverity.Warning ? 1 : severity == LogSeverity.Info ? -1 : 0, 0, 0),
            Text = severity switch { LogSeverity.Warning => "!", LogSeverity.Error => "✕", _ => "i" },
        };

        Shape shape = severity == LogSeverity.Warning
            ? new System.Windows.Shapes.Path { Data = Geometry.Parse("M6.5,0.5 L12.8,12 L0.2,12 Z") }
            : new Ellipse();
        shape.SetResourceReference(Shape.FillProperty, severity switch
        {
            LogSeverity.Warning => "WarningIcon",
            LogSeverity.Error => "ErrorIcon",
            _ => "InfoIcon",
        });
        icon.Children.Add(shape);
        icon.Children.Add(glyph);
        return icon;
    }

    /// <summary>
    /// Offers copying, and filters made from the row that was right-clicked. With several entries
    /// selected there is no one row to make filters from, so only copying is offered.
    /// </summary>
    private void ShowRowMenu(LogTabView tab, LogRow? row)
    {
        var items = new List<Control>
        {
            MenuEntry("Copy", () => tab.CopySelection(), shortcut: "Ctrl+C"),
            MenuEntry("Copy text only", () => tab.CopySelection(textOnly: true), shortcut: "Ctrl+Shift+C"),
        };
        if (row is null)
        {
            ShowMenu(items);
            return;
        }

        LogEntry entry = row.Entry;
        if (entry.Component.Length > 0 || entry.Thread.Length > 0)
        {
            items.Add(new Separator());
        }

        if (entry.Component.Length > 0)
        {
            items.Add(MenuEntry($"Show only {entry.Component}", () => AddFilter(entry.Component, FilterField.Component, hide: false)));
            items.Add(MenuEntry($"Hide {entry.Component}", () => AddFilter(entry.Component, FilterField.Component, hide: true)));
        }

        if (entry.Thread.Length > 0)
        {
            items.Add(MenuEntry($"Show only thread {entry.Thread}", () => AddFilter(entry.Thread, FilterField.Thread, hide: false)));
        }

        if (entry.Timestamp is DateTime time)
        {
            items.Add(new Separator());
            items.Add(MenuEntry("Show after this time", () => SetTimeRange(tab, time, tab.To)));
            items.Add(MenuEntry("Show before this time", () => SetTimeRange(tab, tab.From, time)));
        }

        ShowMenu(items);
    }

    private void SetTimeRange(LogTabView tab, DateTime? from, DateTime? to)
    {
        // Choosing a start after the end, or the other way round, replaces the one it contradicts.
        if (from is DateTime f && to is DateTime t && f > t)
        {
            if (from == tab.From)
            {
                from = null;
            }
            else
            {
                to = null;
            }
        }

        tab.From = from;
        tab.To = to;
        ApplyFilter(tab);
        RebuildFilterList();
    }

    private void AddFilter(string text, FilterField field, bool hide)
    {
        SavedFilter? existing = _settings.Filters.FirstOrDefault(f => f.Field == field && string.Equals(f.Text, text, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            _settings.Filters.Add(new SavedFilter { Text = text, Field = field, Hide = hide });
        }
        else
        {
            existing.Enabled = true;
            existing.Hide = hide;
        }

        RebuildFilterList();
        FiltersChanged();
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
        var text = new LogFilter(
            all: [new FilterTerm(tab.QuickFilter)],
            any: enabled.Where(f => !f.Hide).Select(f => new FilterTerm(f.Text, f.Field)),
            none: enabled.Where(f => f.Hide).Select(f => new FilterTerm(f.Text, f.Field)));
        tab.SetFilter(new ViewFilter(text, tab.Severities, tab.From?.Ticks ?? 0, tab.To?.Ticks ?? long.MaxValue));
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
        else if (view is null || (view.Total == 0 && view.Sources.Any(s => s.File is null && s.Error is null)))
        {

            StatusText.Text = "Opening...";
        }
        else
        {
            string files = _active.Sources.Count == 1 ? "1 file" : string.Create(CultureInfo.CurrentCulture, $"{_active.Sources.Count} files");
            string entries = view.Filtered || view.Shown != view.Total
                ? string.Create(CultureInfo.CurrentCulture, $"{view.Shown:N0} of {view.Total:N0} entries shown")
                : string.Create(CultureInfo.CurrentCulture, $"{view.Total:N0} entries");
            string busy = !view.Scanning ? string.Empty : $"     {(view.Reading ? "Reading" : "Working")}... {view.Percent}%";
            StatusText.Text = $"{files}     {entries}{busy}";
        }

        bool showBar = view is { Scanning: true };
        ProgressBar.Visibility = showBar ? Visibility.Visible : Visibility.Collapsed;
        ProgressBar.Width = showBar ? ActualWidth * view!.Percent / 100 : 0;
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
        ClearFilterButton.IsEnabled = FilterBox.Text.Length > 0;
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

    private void OnClearFilterClick(object sender, RoutedEventArgs e)
    {
        FilterBox.Clear();
        FilterBox.Focus();
    }

    /// <summary>Moves the quick filter into the list, where it stays until it is removed.</summary>
    private void AddQuickFilterToList()
    {
        string text = FilterBox.Text.Trim();
        if (text.Length == 0)
        {
            return;
        }

        SavedFilter? existing = _settings.Filters.FirstOrDefault(f => f.Field == FilterField.Any && string.Equals(f.Text, text, StringComparison.OrdinalIgnoreCase));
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
            _active is null ? "Merge the selected files into one tab" : "Merge into the current tab",
            StartFolder());
        if (choice is not null)
        {
            OpenFiles(choice.Value.Files, choice.Value.Merge);
        }
    }

    /// <summary>
    /// Where the Open dialog starts: beside the log being looked at, or failing that beside the
    /// most recent log that is on this computer. Network folders from the recent list are not
    /// tried, since one that has gone away would hold the dialog up.
    /// </summary>
    private string? StartFolder()
    {
        string? current = _active?.Sources.FirstOrDefault(s => s.Error is null)?.Path;
        if (current is not null)
        {
            return System.IO.Path.GetDirectoryName(current);
        }

        foreach (string recent in _settings.RecentFiles)
        {
            string? folder = System.IO.Path.GetDirectoryName(recent);
            if (folder is not null && !folder.StartsWith(@"\\", StringComparison.Ordinal) && Directory.Exists(folder))
            {
                return folder;
            }
        }

        return null;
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
                    Content = new PathText { Path = path },
                    ToolTip = path + "\nClick to open, Ctrl+click to merge",
                };
                AutomationProperties.SetName(button, path);
                button.Click += (_, _) =>
                {
                    // With Ctrl held the log joins the current tab, as it does when dropping a file.
                    bool merge = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
                    RecentPopup.IsOpen = false;
                    OpenFiles([path], merge);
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
