using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FileDeck.Files;

namespace FileDeck;

// The tabs: each has a button of its own that lives as long as the tab does. (It used to be made anew whenever anything
// changed anywhere, also while the mouse was pressing it.)
internal sealed partial class MainWindow
{
    /// <summary>One tab: a folder, or two side by side.</summary>
    private sealed class Tab(Pane left)
    {
        public Pane Left = left;
        public Pane? Right;
        public Pane Active = left;
        public double Share = 0.5;

        public readonly Button Button = new() { Padding = new Thickness(10, 3, 4, 3), Margin = new Thickness(0, 0, 4, 0), Height = 32, MinWidth = 60, Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        public readonly TextBlock Icon = Ui.Glyph("", 13), Name = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5 };
        public Button? Cross;

        public void Close() { Left.Close(); Right?.Close(); }
    }

    private readonly ScrollViewer _stripView = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
    private readonly Stack<(SavedTab Tab, int At)> _closed = new();

    private Grid TabBar()
    {
        _stripView.Content = _strip;
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        row.Children.Add(_stripView);
        row.Children.Add(Ui.IconButton(G.Add, "New tab", () => NewTab(Pane.Home), 13, "New tab (Ctrl+T)"));
        var bar = new Grid { Background = Brushes.Transparent };
        bar.Children.Add(row);
        bar.SizeChanged += (_, _) => FitTabs(bar.ActualWidth);
        _strip.SizeChanged += (_, _) => FitTabs(bar.ActualWidth);
        bar.PreviewMouseWheel += (_, e) => { e.Handled = true; _stripView.ScrollToHorizontalOffset(_stripView.HorizontalOffset - e.Delta); };
        // the empty part beside them
        bar.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2 && e.OriginalSource == bar) NewTab(Pane.Home); };
        HookTabDrag();
        return bar;
    }

    /// <summary>Many tabs get narrower; the "+" is always there, and what still doesn't fit can be scrolled to.</summary>
    private void FitTabs(double room)
    {
        room -= 40;
        if (room <= 0 || _tabs.Count == 0) return;
        _stripView.MaxWidth = room;
        var each = Math.Clamp(room / _tabs.Count - 4, 100, 250);
        foreach (var t in _tabs)
        {
            t.Button.MaxWidth = each;
            // with little room the name matters more than a cross on each (the middle button closes them, too)
            t.Cross!.Visibility = each < 130 && t != _tab ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private Pane NewPane(string path, string? select = null)
    {
        var p = new Pane(this);
        p.Went += () => { ShowTabs(); if (IsCurrent(p)) { FillSide(); _preview.Show(p); } };
        p.Picked += () => { if (IsCurrent(p)) _preview.Show(p); };
        if (path != Pane.Home) p.Begin(path, select);
        return p;
    }

    private Tab Make(SavedTab saved, string? select = null)
    {
        var t = new Tab(NewPane(saved.Left, select));
        if (saved.Right is { } r) t.Right = NewPane(r);

        var row = new DockPanel();
        t.Icon.Margin = new Thickness(0, 0, 7, 0);
        row.Children.Add(t.Icon);
        var cross = t.Cross = Ui.IconButton(G.Close, "Close tab", () => CloseTab(t), 9, "Close tab (Ctrl+W)");
        (cross.Width, cross.Height, cross.Margin) = (22, 22, new Thickness(6, 0, 0, 0));
        // it lies on the tab's own button, which would take the click for itself and bring the closed tab back
        cross.Click += (_, e) => e.Handled = true;
        DockPanel.SetDock(cross, Dock.Right);
        row.Children.Add(cross);
        row.Children.Add(t.Name);
        var b = t.Button;
        b.Content = row;
        b.Click += (_, _) => { if (t != _tab) Show(t); };
        b.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { e.Handled = true; CloseTab(t); } };
        b.PreviewMouseLeftButtonDown += (_, e) => { if (!cross.IsMouseOver) (_dragTab, _dragStart) = (t, e.GetPosition(_strip)); };
        b.PreviewMouseRightButtonUp += (_, e) => { e.Handled = true; TabMenu(t); };
        // files can be dropped on a tab; held over it for a moment they bring it to the front
        t.Left.HookDrop(b, () => t.Active.HasFolder ? t.Active.Path : null, spring: false);
        var hold = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        hold.Tick += (_, _) => { hold.Stop(); if (_tabs.Contains(t) && t != _tab) Show(t); };
        b.DragEnter += (_, _) => { if (t != _tab) hold.Start(); };
        b.DragLeave += (_, _) => hold.Stop();
        b.PreviewDrop += (_, _) => hold.Stop();
        return t;
    }

    private void TabMenu(Tab t)
    {
        var m = new MenuBuilder();
        var at = _tabs.IndexOf(t);
        m.Add("New tab", () => NewTab(Pane.Home), G.Add, "Ctrl+T");
        m.Add("Duplicate this tab", () => { var copy = Make(new(t.Left.Path, t.Right?.Path)); _tabs.Insert(_tabs.IndexOf(t) + 1, copy); Show(copy); }, G.Copy);
        m.Add("Move to a new window", () => { var saved = new SavedTab(t.Left.Path, t.Right?.Path); CloseTab(t, remember: false); App.NewWindow(saved); }, G.Window, enabled: _tabs.Count > 1);
        m.Add("Open the closed tab again", Reopen, G.History, "Ctrl+Shift+T", _closed.Count > 0);
        m.Line();
        m.Add("Close", () => CloseTab(t), G.Close, "Ctrl+W");
        m.Add("Close the others", () => { foreach (var o in _tabs.Where(o => o != t).ToList()) CloseTab(o); }, enabled: _tabs.Count > 1);
        m.Add("Close those to the right", () => { foreach (var o in _tabs.Skip(at + 1).ToList()) CloseTab(o); }, enabled: at < _tabs.Count - 1);
        m.Menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        m.Menu.IsOpen = true;
    }

    /// <summary>An empty one at the end; a folder beside the tab it was opened from.</summary>
    public void NewTab(string path, bool show = true, string? select = null)
    {
        var t = Make(new SavedTab(path), select);
        _tabs.Insert(path == Pane.Home ? _tabs.Count : _tabs.IndexOf(_tab) + 1, t);
        if (show) Show(t); else ShowTabs();
    }

    private void NextTab(int by) => Show(_tabs[(_tabs.IndexOf(_tab) + by + _tabs.Count) % _tabs.Count]);

    private void Show(Tab t)
    {
        _tab = t;
        _panes.Children.Clear();
        _panes.ColumnDefinitions.Clear();
        _panes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(t.Share, GridUnitType.Star), MinWidth = 160 });
        _panes.Children.Add(t.Left);
        Grid.SetColumn(t.Left, 0);
        if (t.Right is { } right)
        {
            _panes.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _panes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - t.Share, GridUnitType.Star), MinWidth = 160 });
            var split = Splitter();
            split.DragCompleted += (_, _) => t.Share = t.Left.ActualWidth / Math.Max(1, t.Left.ActualWidth + right.ActualWidth);
            Grid.SetColumn(split, 1);
            Grid.SetColumn(right, 2);
            _panes.Children.Add(split);
            _panes.Children.Add(right);
        }
        _compareButton.Visibility = t.Right is null ? Visibility.Collapsed : Visibility.Visible;
        PictureSizes();
        ShowTabs();
        FillSide();
        ShowActive();
        _tab.Active.FocusList();
        Dispatcher.BeginInvoke(() => { if (_tabs.Contains(t)) t.Button.BringIntoView(); }, DispatcherPriority.Loaded);
    }

    public bool IsCurrent(Pane p) => _tab?.Active == p;
    public Pane? Other(Pane p) => _tab.Right is null ? null : p == _tab.Left ? _tab.Right : _tab.Left;

    /// <summary>The user went to the other half.</summary>
    public void Activate(Pane p)
    {
        if (_tab is null || _tab.Active == p || p != _tab.Left && p != _tab.Right) return;
        _tab.Active = p;
        ShowActive();
        ShowTabs();
        FillSide();
    }

    private void ShowActive()
    {
        _tab.Left.Mark(_tab.Active == _tab.Left, _tab.Right is not null);
        _tab.Right?.Mark(_tab.Active == _tab.Right, true);
        _preview.Show(_tab.Active);
    }

    /// <summary>Puts the buttons in the tabs' order, and on each what it stands for now.</summary>
    private void ShowTabs()
    {
        if (_tab is null) return;
        Title = _tab.Active.Title + " – FileDeck";
        if (!_strip.Children.Cast<UIElement>().SequenceEqual(_tabs.Select(t => t.Button)))
        {
            for (var i = _strip.Children.Count - 1; i >= 0; i--) if (_tabs.TrueForAll(t => t.Button != _strip.Children[i])) _strip.Children.RemoveAt(i);
            foreach (var (i, t) in _tabs.Index())
            {
                if (i < _strip.Children.Count && _strip.Children[i] == t.Button) continue;
                _strip.Children.Remove(t.Button);
                _strip.Children.Insert(i, t.Button);
            }
        }
        foreach (var t in _tabs)
        {
            var (p, current) = (t.Active, t == _tab);
            t.Icon.Text = p.Searching ? G.Search : Places.Glyph(p.Path);
            t.Icon.SetResourceReference(TextBlock.ForegroundProperty, current ? "Accent" : "Muted");
            t.Name.Text = t.Right is null ? p.Title : $"{t.Left.Title}  |  {t.Right.Title}";
            t.Name.FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal;
            t.Button.ToolTip = p.Path.Length > 0 && !Far.Is(p.Path) ? p.Path : null;
            if (current) t.Button.SetResourceReference(BackgroundProperty, "Panel"); else t.Button.Background = Brushes.Transparent;
            Ui.AutomationName(t.Button, "Tab " + p.Title);
            Ui.AutomationName(t.Cross!, "Close tab " + p.Title);
        }
        FitTabs(((FrameworkElement)((FrameworkElement)_stripView.Parent).Parent).ActualWidth);
    }

    private void CloseTab(Tab t, bool remember = true)
    {
        var i = _tabs.IndexOf(t);
        if (i < 0) return;
        if (_tabs.Count == 1) { Close(); return; }
        if (remember) _closed.Push((new(t.Left.Path, t.Right?.Path), i));
        _tabs.RemoveAt(i);
        t.Close();
        if (t == _dragTab) _dragTab = null;
        if (t == _tab) Show(_tabs[Math.Min(i, _tabs.Count - 1)]); else ShowTabs();
    }

    private void Reopen()
    {
        if (!_closed.TryPop(out var last)) return;
        var t = Make(last.Tab);
        _tabs.Insert(Math.Min(last.At, _tabs.Count), t);
        Show(t);
    }

    // dragging a tab sideways moves it; the strip holds the mouse so the tab can move under it
    private Tab? _dragTab;
    private Point _dragStart;
    private bool _dragging;

    private void HookTabDrag()
    {
        _strip.PreviewMouseMove += (_, e) =>
        {
            if (_dragTab is null) return;
            if (e.LeftButton != MouseButtonState.Pressed) { EndTabDrag(); return; }
            var x = e.GetPosition(_strip).X;
            if (!_dragging)
            {
                if (Math.Abs(x - _dragStart.X) < 8) return;
                _dragging = true;
                if (_dragTab != _tab) Show(_dragTab);
                _strip.CaptureMouse();
            }
            var i = _tabs.IndexOf(_dragTab);
            foreach (var j in new[] { i - 1, i + 1 })
            {
                if (i < 0 || j < 0 || j >= _tabs.Count) continue;
                var other = _tabs[j].Button;
                var center = other.TranslatePoint(default, _strip).X + other.ActualWidth / 2;
                if (j > i ? x <= center : x >= center) continue;
                (_tabs[i], _tabs[j]) = (_tabs[j], _tabs[i]);
                ShowTabs();
                break;
            }
        };
        _strip.PreviewMouseLeftButtonUp += (_, e) => { if (_dragging) e.Handled = true; EndTabDrag(); };
        _strip.LostMouseCapture += (_, e) => { if (_dragging && e.OriginalSource == _strip) EndTabDrag(); };
    }

    private void EndTabDrag()
    {
        _dragTab = null;
        if (!_dragging) return;
        _dragging = false;
        _strip.ReleaseMouseCapture();
    }

    // ---------- two folders ----------

    public void Beside(string path)
    {
        if (_tab.Right is null) { _tab.Right = NewPane(path); Show(_tab); }
        else Other(_tab.Active)!.Go(path);
    }

    private void ToggleSplit()
    {
        if (_tab.Right is null) { _tab.Right = NewPane(_tab.Active.Path); Show(_tab); return; }
        // the half one is in stays
        var (stay, go) = _tab.Active == _tab.Right ? (_tab.Right, _tab.Left) : (_tab.Left, _tab.Right);
        go.Close();
        (_tab.Left, _tab.Right, _tab.Active) = (stay, null, stay);
        Show(_tab);
    }
}
