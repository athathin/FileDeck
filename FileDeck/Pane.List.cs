using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using FileDeck.Files;
using FileDeck.Shell;

namespace FileDeck;

// The list itself: its two looks, the selection, the mouse, and dragging out of it and into it.
internal sealed partial class Pane
{
    private readonly ListView _list = new() { AllowDrop = true, IsTextSearchEnabled = false, Focusable = true };
    private readonly Canvas _band = new() { IsHitTestVisible = false, ClipToBounds = true };
    private readonly Rectangle _bandBox = new() { StrokeThickness = 1, RadiusX = 3, RadiusY = 3, Visibility = Visibility.Collapsed };
    private Look _look = new();
    private bool _lookOfSearch, _lookOfBin;
    /// <summary>The side of its pictures now, when it shows any.</summary>
    public double Side { get; private set; }
    private readonly Dictionary<SortBy, GridViewColumn> _columns = [];

    public List<Entry> Selected => [.. _list.SelectedItems.Cast<Entry>()];
    private bool Tiles => _look.View != View.Details;

    private void SetUpList()
    {
        Ui.AutomationName(_list, "Files");
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetScrollUnit(_list, ScrollUnit.Pixel);
        // moving with Ctrl held, or typing, must not be taken for something else
        KeyboardNavigation.SetDirectionalNavigation(_list, KeyboardNavigationMode.Contained);
        _bandBox.SetResourceReference(Shape.StrokeProperty, "Accent");
        _bandBox.Fill = new SolidColorBrush(Color.FromArgb(40, 0x7C, 0x5C, 0xFF));
        _band.Children.Add(_bandBox);

        _list.SelectionChanged += (_, _) => { if (!_banding) SelectionDone(); };
        _list.SizeChanged += (_, _) => FitColumns();
        _list.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, e) =>
        {
            if (e.OriginalSource is GridViewColumnHeader { Column: { } c } && _columns.FirstOrDefault(x => x.Value == c) is { Value: not null } by) SortOn(by.Key);
        }));
        _list.AddHandler(Thumb.DragDeltaEvent, new DragDeltaEventHandler((_, e) => { if (e.OriginalSource is Thumb { TemplatedParent: GridViewColumnHeader }) FitColumns(); }));
        _list.PreviewMouseLeftButtonDown += MouseDownInList;
        _list.PreviewMouseMove += MouseMoveInList;
        _list.PreviewMouseLeftButtonUp += MouseUpInList;
        _list.LostMouseCapture += (_, _) => EndBand();
        _list.MouseDoubleClick += (_, e) => { if (e.ChangedButton == MouseButton.Left && !InBox(e) && !OnTick(e) && At(e) is { } x) { e.Handled = true; OpenIt([x]); } };
        _list.PreviewMouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle && At(e) is { Folder: true } f) { e.Handled = true; _window.NewTab(f.Path, show: false); } };
        _list.PreviewKeyDown += (_, _) => _slow?.Stop();
        _list.PreviewMouseRightButtonDown += (_, e) =>
        {
            _slow?.Stop();
            if (InBox(e) || InHeader(e)) return;
            var x = At(e);
            if (x is null) _list.UnselectAll();
            else if (!_list.SelectedItems.Contains(x)) _list.SelectedItem = x;
            _rightDown = x is null ? null : e.GetPosition(_list);
        };
        _list.PreviewMouseRightButtonUp += (_, _) => _rightDown = null;
        _list.MouseRightButtonUp += (_, e) => { if (Above<GridViewColumnHeader>(e.OriginalSource) is not null) { e.Handled = true; Open(ColumnMenu(), null); } else if (!InBox(e) && e.OriginalSource is not GridViewColumnHeader && !InHeader(e)) { e.Handled = true; ShowMenu((Keyboard.Modifiers & ModifierKeys.Shift) != 0, null); } };
        _list.PreviewMouseWheel += (_, e) =>
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
            e.Handled = true;
            var v = Math.Clamp(Array.IndexOf(BySize, _look.View) + Math.Sign(e.Delta), 0, BySize.Length - 1);
            if (BySize[v] != _look.View) Change(_look with { View = BySize[v] });
        };
        _list.TextInput += (_, e) => TypeAhead(e.Text);
        _list.DragOver += (_, e) => { var to = DropAt(e); Over(e, to); Spring(e.Effects == DragDropEffects.None ? null : to); };
        _list.DragLeave += (_, _) => { Highlight(null); Spring(null); };
        _list.Drop += (_, e) => { var to = DropAt(e); Highlight(null); Spring(null); Dropped(e, to); };
        SetLook(Store.Current.Look);
    }

    private void SelectionDone()
    {
        _slow?.Stop();
        ShowStatus();
        Picked?.Invoke();
    }

    // ---------- how it looks ----------

    /// <summary>The same again, in the colors of now.</summary>
    public void Repaint()
    {
        _shown = null;
        SetLook(_look, _lookOfSearch, _lookOfBin);
        if (Path == Home && !Searching) ShowHome();
    }

    private static readonly View[] BySize = [View.Details, View.List, View.Small, View.Medium, View.Large, View.Huge];
    private (View View, bool Search, bool Bin, int Columns, bool Ticks)? _shown;

    private void SetLook(Look look, bool search = false, bool bin = false)
    {
        (_look, _lookOfSearch, _lookOfBin) = (look, search, bin);
        var now = (look.View, search, bin, look.Columns, Store.Current.TickBoxes);
        if (_shown == now) { Arrows(); return; }
        _shown = now;
        _list.Tag = Store.Current.TickBoxes ? "ticks" : null;
        var down = look.View == View.List;
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, down ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(_list, down ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
        Side = 0;
        _columns.Clear();
        if (look.View == View.Details)
        {
            var grid = new GridView { AllowsColumnReorder = false };
            void Column(SortBy by, string? cell)
            {
                var c = new GridViewColumn { CellTemplate = cell is null ? FactCell(by) : (DataTemplate)Application.Current.Resources[cell], Width = WidthOf(by) };
                _columns[by] = c;
                grid.Columns.Add(c);
            }
            Column(SortBy.Name, "NameCell");
            if (search || bin) Column(SortBy.Where, "WhereCell");
            if (look.Has(SortBy.Modified)) Column(SortBy.Modified, "DateCell");
            if (look.Has(SortBy.Type)) Column(SortBy.Type, "TypeCell");
            foreach (var f in Facts.Columns) if (look.Has(f.By)) Column(f.By, null);
            if (look.Has(SortBy.Size)) Column(SortBy.Size, "SizeCell");
            _list.ItemTemplate = null;
            _list.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel)));
            _list.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "Row");
            _list.View = grid;
            Arrows();
            FitColumns();
        }
        else
        {
            var (side, tile) = look.View switch { View.List => (0.0, new Size(260, 28)), View.Small => (0.0, new Size(220, 28)), View.Medium => (64.0, new Size(108, 122)), View.Large => (128.0, new Size(160, 188)), _ => (240.0, new Size(272, 300)) };
            Side = side;
            if (side > 0) _window.PictureSizes();
            var panel = new FrameworkElementFactory(typeof(TilePanel));
            panel.SetValue(TilePanel.TileProperty, tile);
            panel.SetValue(TilePanel.DownProperty, down);
            _list.View = null;
            _list.ItemsPanel = new ItemsPanelTemplate(panel);
            _list.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "TileItem");
            _list.SetResourceReference(ItemsControl.ItemTemplateProperty, side > 0 ? "Tile" : "NameCell");
        }
    }

    private void Arrows()
    {
        foreach (var (by, c) in _columns)
        {
            var name = by switch { SortBy.Where => _lookOfBin ? "Was in" : "Folder", SortBy.Modified when _lookOfBin => "Deleted", >= SortBy.Created => Facts.Columns.First(f => f.By == by).Label, _ => by.ToString() };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Text = name, FontSize = 12, Foreground = Ui.R(by == _look.Sort && !_lookOfSearch ? "Text" : "Muted") });
            if (by == _look.Sort && (!_lookOfSearch || _sortedSearch))
            {
                var arrow = Ui.Glyph(_look.Down ? G.Down : G.Up, 9);
                arrow.Margin = new Thickness(5, 1, 0, 0);
                row.Children.Add(arrow);
            }
            c.Header = row;
        }
    }

    /// <summary>The name takes what the others leave.</summary>
    private void FitColumns()
    {
        if (_look.View != View.Details || _list.ActualWidth <= 0 || !_columns.TryGetValue(SortBy.Name, out var name)) return;
        var rest = _list.ActualWidth - 12 - 16;
        // in a narrow pane the least important ones step back, the type first: the name needs so much for itself
        void Give(SortBy by, double least)
        {
            if (!_columns.TryGetValue(by, out var c)) return;
            var width = c.Width > 0 ? c.Width : WidthOf(by);
            c.Width = rest - width >= least ? width : 0;
            rest -= c.Width;
        }
        Give(SortBy.Where, 0);
        Give(SortBy.Size, 0);
        // (what somebody added comes before what is always there)
        foreach (var f in Facts.Columns) Give(f.By, 130);
        Give(SortBy.Modified, 170);
        Give(SortBy.Type, _columns.ContainsKey(SortBy.Where) ? 270 : 210);
        name.Width = Math.Max(120, rest);
    }

    private static double WidthOf(SortBy by) => by switch { SortBy.Name => 300, SortBy.Where => 280, SortBy.Modified => 136, SortBy.Type => 150, SortBy.Size => 92, _ => Facts.Columns.First(f => f.By == by).Width };

    /// <summary>A plain cell for a column that was added.</summary>
    private static DataTemplate FactCell(SortBy by)
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding($"[{by}]") { Mode = System.Windows.Data.BindingMode.OneWay });
        text.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        text.SetValue(TextBlock.FontSizeProperty, 12.5);
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        text.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        return new DataTemplate { VisualTree = text };
    }

    private ContextMenu ColumnMenu()
    {
        var m = new ContextMenu();
        foreach (var c in Columns()) m.Items.Add(c);
        return m;
    }

    private IEnumerable<Control> Columns()
    {
        MenuItem One(SortBy by, string label) => Choice(label, _look.Has(by), () =>
        {
            Change(_look with { View = View.Details, Columns = _look.Columns ^ 1 << (int)by });
            if (_columns.TryGetValue(by, out var c) && c.Width == 0) _window.Say($"There is no room for \"{label}\" now. It shows when the window is wider.");
        });
        yield return One(SortBy.Modified, "Date modified");
        yield return One(SortBy.Type, "Type");
        yield return One(SortBy.Size, "Size");
        yield return new Separator();
        foreach (var f in Facts.Columns) yield return One(f.By, f.Label);
        yield return new Separator();
        yield return Ui.Item("The usual ones", () => Change(_look with { Columns = Look.Usual }), G.Undo, enabled: _look.Columns != Look.Usual);
    }

    private bool _sortedSearch;

    private void SortOn(SortBy by)
    {
        // dates and sizes are looked at from the top: the newest, the biggest
        var down = by == _look.Sort && (!_lookOfSearch || _sortedSearch) ? !_look.Down : by is SortBy.Modified or SortBy.Size or SortBy.Created or SortBy.Taken;
        Change(_look with { Sort = by, Down = down });
    }

    private async void Change(Look look)
    {
        var chosen = Selected.Select(e => e.Path).ToList();
        var sort = look.Sort != _look.Sort || look.Down != _look.Down || look.Group != _look.Group;
        var group = look.Group != GroupBy.None || _look.Group != GroupBy.None;
        if (Searching) _sortedSearch |= sort;
        else if (Path != Home) Store.SetLook(Path, look);
        SetLook(look, _lookOfSearch, _lookOfBin);
        if (sort)
        {
            var (items, stop) = (_items, _stop.Token);
            if (Facts.Read(look.Sort))
            {
                _status.Text = "Reading the files…";
                try { var some = items.ToList(); await Task.Run(() => Facts.Fill(some, stop)); }
                catch (OperationCanceledException) { return; }
                // (somebody went on meanwhile)
                if (items != _items || _look != look) return;
                ShowStatus();
            }
            var all = items.ToList();
            all.Sort(Listing.Order(look));
            items.Fill(all);
        }
        if (group) ShowItems();
        Select(chosen);
        MeasureFolders();
    }

    private static MenuItem Choice(string label, bool on, Action click, string? keys = null) => Ui.Item(label, click, on ? G.Check : null, keys);

    private IEnumerable<Control> Views()
    {
        foreach (var (v, label) in new[] { (View.Details, "Details"), (View.Medium, "Medium icons"), (View.Large, "Large icons"), (View.Huge, "Extra large icons"), (View.List, "List"), (View.Small, "Small icons") }.OrderBy(x => Array.IndexOf(BySize, x.Item1)))
            yield return Choice(label, _look.View == v, () => Change(_look with { View = v }), $"Ctrl+Shift+{(int)v + 1}");
        yield return new Separator();
        yield return Choice("Boxes to tick", Store.Current.TickBoxes, _window.ToggleTicks);
        yield return Choice("Show hidden files", Store.Current.ShowHidden, _window.ToggleHidden, "Ctrl+H");
        yield return Choice("Show how large folders are", Store.Current.FolderSizes, _window.ToggleSizes);
        if (HasFolder) yield return Choice("Show every folder like this one", false, () => { var look = _look; Store.Update(x => { x.Look = look; x.Looks.Clear(); }); });
    }

    private IEnumerable<Control> Sorts()
    {
        foreach (var (s, label) in new[] { (SortBy.Name, "Name"), (SortBy.Modified, "Date modified"), (SortBy.Type, "Type"), (SortBy.Size, "Size") }.Concat(Facts.Columns.Where(f => _look.Has(f.By) || _look.Sort == f.By).Select(f => (f.By, f.Label))))
            yield return Choice(label, _look.Sort == s, () => { if (_look.Sort != s) SortOn(s); });
        yield return new Separator();
        yield return Choice("Ascending", !_look.Down, () => Change(_look with { Down = false }));
        yield return Choice("Descending", _look.Down, () => Change(_look with { Down = true }));
    }

    private IEnumerable<Control> Groups()
    {
        foreach (var (g, label) in new[] { (GroupBy.None, "None"), (GroupBy.Letter, "Name"), (GroupBy.Modified, "Date modified"), (GroupBy.Type, "Type"), (GroupBy.Size, "Size") })
            yield return Choice(label, _look.Group == g, () => Change(_look with { Group = g, View = g == GroupBy.None ? _look.View : View.Details }));
    }

    private ContextMenu LookMenu()
    {
        var m = new MenuBuilder();
        foreach (var v in Views()) m.Menu.Items.Add(v);
        m.Line();
        m.Sub("Sort by", G.Sort, [.. Sorts()]);
        m.Sub("Group by", G.Group, [.. Groups()]);
        m.Sub("Columns", G.Columns, [.. Columns()]);
        return m.Menu;
    }

    private bool Grouped => _look.Group != GroupBy.None && !Tiles && !_lookOfSearch;

    /// <summary>Hands the list what it shows, in groups when they are wanted.</summary>
    private void ShowItems()
    {
        var by = Grouped ? _look.Group : GroupBy.None;
        if (by != GroupBy.None && _list.GroupStyle.Count == 0)
            _list.GroupStyle.Add(new GroupStyle { HeaderTemplate = (DataTemplate)Application.Current.Resources["GroupHead"] });
        if (by == GroupBy.None && _list.GroupStyle.Count > 0) _list.GroupStyle.Clear();
        VirtualizingPanel.SetIsVirtualizingWhenGrouping(_list, by != GroupBy.None);
        if (by != GroupBy.None)
        {
            var view = System.Windows.Data.CollectionViewSource.GetDefaultView(_items);
            view.GroupDescriptions.Clear();
            view.GroupDescriptions.Add(new InGroups(by));
        }
        else if (System.Windows.Data.CollectionViewSource.GetDefaultView(_items) is { GroupDescriptions.Count: > 0 } old) old.GroupDescriptions.Clear();
        _list.ItemsSource = _items;
    }

    private sealed class InGroups(GroupBy by) : System.ComponentModel.GroupDescription
    {
        private readonly DateTime _now = DateTime.Now;
        public override object GroupNameFromItem(object item, int level, System.Globalization.CultureInfo culture) => Listing.GroupOf((Entry)item, by, _now).Name;
    }

    public void SetView(int nth) { if (Path != Home || Searching) Change(_look with { View = (View)nth }); }

    // ---------- the selection ----------

    private void Select(IReadOnlyCollection<string> paths, bool scroll = true)
    {
        if (paths.Count == 0) { SelectionDone(); if (_window.IsCurrent(this)) FocusList(); return; }
        var set = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        _banding = true;   // (one report for all of them)
        _list.UnselectAll();
        Entry? first = null;
        foreach (var e in _items)
            if (set.Contains(e.Path)) { _list.SelectedItems.Add(e); first ??= e; }
        _banding = false;
        SelectionDone();
        if (first is null) return;
        if (scroll) _list.ScrollIntoView(first);
        if (_window.IsCurrent(this)) FocusList();
    }

    /// <summary>To the selected thing, or to the list when there is none; not away from a box somebody is typing in.</summary>
    public void FocusList()
    {
        if (Path == Home && !Searching) { if (_window.IsCurrent(this)) Keyboard.Focus(_window); return; }
        Dispatcher.BeginInvoke(() =>
        {
            if (Keyboard.FocusedElement is TextBox { IsVisible: true } b && (b == _find || b == _address || b.Tag is "rename")) return;
            if (!_window.IsCurrent(this)) return;
            if (_list.SelectedItem is { } x && _list.ItemContainerGenerator.ContainerFromItem(x) is ListViewItem c) c.Focus();
            else _list.Focus();
        }, DispatcherPriority.Input);
    }

    /// <summary>The one after, or before, the selected one; for the quick look.</summary>
    public void Next(int by)
    {
        if (_items.Count == 0) return;
        var i = Math.Clamp((_list.SelectedItem is Entry e ? _items.IndexOf(e) : -1) + by, 0, _items.Count - 1);
        _list.SelectedItem = _items[i];
        _list.ScrollIntoView(_items[i]);
    }

    private string _letters = "";
    private long _letterAt;

    /// <summary>Typing goes to the next thing whose name begins like that.</summary>
    private void TypeAhead(string text)
    {
        if (text.Length == 0 || char.IsControl(text[0]) || _items.Count == 0) return;
        var now = Environment.TickCount64;
        if (now - _letterAt > 900) _letters = "";
        _letterAt = now;
        // the same letter again: the next one with it
        var again = _letters.Length > 0 && _letters.All(c => c == text[0]) && text.Length == 1;
        _letters += text;
        var look = Query.Fold(again ? text : _letters);
        var from = Math.Max(0, _list.SelectedIndex) + (again || _letters.Length == 1 ? 1 : 0);
        for (var i = 0; i < _items.Count; i++)
        {
            var e = _items[(from + i) % _items.Count];
            if (!Query.Fold(e.Name).StartsWith(look, StringComparison.Ordinal)) continue;
            _list.SelectedItem = e;
            _list.ScrollIntoView(e);
            FocusList();
            return;
        }
    }

    internal bool Typing => Environment.TickCount64 - _letterAt < 900 && _letters.Length > 0;

    // ---------- the mouse ----------

    private static T? Above<T>(object? from) where T : DependencyObject
    {
        for (var d = from as DependencyObject; d is not null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is T t) return t;
        return null;
    }

    private static Entry? At(RoutedEventArgs e) => Above<ListViewItem>(e.OriginalSource)?.DataContext as Entry;
    private static bool InBox(RoutedEventArgs e) => Above<TextBox>(e.OriginalSource) is not null;
    private static bool OnTick(RoutedEventArgs e) => Above<CheckBox>(e.OriginalSource) is not null;
    private static bool InHeader(RoutedEventArgs e) => Above<GridViewColumnHeader>(e.OriginalSource) is not null || Above<ScrollBar>(e.OriginalSource) is not null;

    /// <summary>On the name or its picture, and not in the empty part of the row.</summary>
    private bool OnName(MouseEventArgs e)
    {
        if (Tiles) return e.OriginalSource is TextBlock or Image || Above<ListViewItem>(e.OriginalSource) is { IsSelected: true };
        return e.OriginalSource is Image || e.OriginalSource is TextBlock { Name: "T" } t && e.GetPosition(t).X <= NameWidth(t) + 8;
    }

    private static double NameWidth(TextBlock t) =>
        new FormattedText(t.Text, System.Globalization.CultureInfo.CurrentUICulture, t.FlowDirection, new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch), t.FontSize, Brushes.Black, 1).Width;

    private Point _down;
    private Entry? _pressed;
    private bool _canDrag, _onlyThis;

    private void MouseDownInList(object sender, MouseButtonEventArgs e)
    {
        _pressed = null;
        _slow?.Stop();
        if (InBox(e) || InHeader(e)) return;
        if (OnTick(e)) { EndRename(); (_bandReady, _onlyThis, _again) = (false, false, false); return; }
        // (a click that only brings the window or this side to the front, or ends another renaming, isn't meant for the name)
        var here = _renaming is null && _list.IsKeyboardFocusWithin && _window.IsActive && Environment.TickCount64 - _window.InFrontSince > 400;
        EndRename();
        _down = e.GetPosition(_list);
        var x = At(e);
        var chosen = x is not null && _list.SelectedItems.Contains(x);
        if (x is not null && (chosen || OnName(e)))
        {
            (_pressed, _canDrag) = (x, true);
            _again = here && chosen && _list.SelectedItems.Count == 1 && Keyboard.Modifiers == ModifierKeys.None && e.ClickCount == 1 && e.OriginalSource is TextBlock { Name: "T" } && OnName(e);
            // several are selected and one of them is pressed: they may be about to be dragged, so they stay selected for now
            _onlyThis = chosen && _list.SelectedItems.Count > 1 && Keyboard.Modifiers == ModifierKeys.None && e.ClickCount == 1;
            if (_onlyThis) { e.Handled = true; Above<ListViewItem>(e.OriginalSource)?.Focus(); }
            return;
        }
        if (x is null && Keyboard.Modifiers == ModifierKeys.None) { _list.UnselectAll(); _list.Focus(); }
        _bandFrom = _down;
        _bandReady = true;
    }

    private void MouseMoveInList(object sender, MouseEventArgs e)
    {
        if (_rightDown is { } from && e.RightButton == MouseButtonState.Pressed)
        {
            var now = e.GetPosition(_list);
            if (Math.Abs(now.X - from.X) < 6 && Math.Abs(now.Y - from.Y) < 6) return;
            _rightDown = null;
            DragOut();
            e.Handled = true;
            return;
        }
        if (e.LeftButton != MouseButtonState.Pressed) { _pressed = null; _bandReady = false; return; }
        var at = e.GetPosition(_list);
        if (_banding && _bandOn) { MoveBand(at); return; }
        if (Math.Abs(at.X - _down.X) < 5 && Math.Abs(at.Y - _down.Y) < 5) return;
        if (_pressed is not null && _canDrag)
        {
            _canDrag = _onlyThis = _again = false;
            DragOut();
            _pressed = null;
        }
        else if (_bandReady) StartBand(at);
        // the list itself must not select along while the button is down
        if (_pressed is not null || _bandReady || _bandOn) e.Handled = true;
    }

    private void MouseUpInList(object sender, MouseButtonEventArgs e)
    {
        _bandReady = false;
        if (_bandOn) { EndBand(); _list.ReleaseMouseCapture(); e.Handled = true; return; }
        if (_onlyThis && _pressed is { } x) { _list.SelectedItem = null; _list.SelectedItem = x; }
        else if (_again && _pressed is { } same) RenameSoon(same);
        _onlyThis = _again = false;
        _pressed = null;
    }

    // ---------- a second, slower click on the name ----------

    private bool _again;
    private DispatcherTimer? _slow;

    /// <summary>As in File Explorer: once it's sure that no double click comes of it, and nothing else happened meanwhile.</summary>
    private void RenameSoon(Entry e)
    {
        var path = Path;
        _slow?.Stop();
        _slow = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(GetDoubleClickTime() + 50) };
        _slow.Tick += (s, _) =>
        {
            ((DispatcherTimer)s!).Stop();
            if (Path == path && _list.IsKeyboardFocusWithin && Selected is [var one] && one == e && Mouse.LeftButton == MouseButtonState.Released && Mouse.RightButton == MouseButtonState.Released) Rename();
        };
        _slow.Start();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    // ---------- the band drawn around things ----------

    private bool _bandReady, _bandOn, _banding;
    private Point _bandFrom;
    private double _bandScroll;
    private HashSet<Entry> _bandBase = [];
    private DispatcherTimer? _bandTimer;

    private ScrollViewer? Scroller => field ??= FindIn<ScrollViewer>(_list);

    private static T? FindIn<T>(DependencyObject d) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if (c is T t || (t = FindIn<T>(c)!) is not null) return t;
        }
        return null;
    }

    private void StartBand(Point at)
    {
        (_bandReady, _bandOn, _banding) = (false, true, true);
        _bandScroll = Scroller is { } sc ? sc.VerticalOffset + sc.HorizontalOffset : 0;
        _bandBase = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0 ? [.. Selected] : [];
        _bandBox.Visibility = Visibility.Visible;
        _list.CaptureMouse();
        _bandTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(30), DispatcherPriority.Input, (_, _) =>
        {
            if (!_bandOn || Scroller is not { } s) return;
            var sideways = _look.View == View.List;
            var (at, end) = sideways ? (Mouse.GetPosition(_list).X, _list.ActualWidth) : (Mouse.GetPosition(_list).Y, _list.ActualHeight);
            var by = Math.Clamp(at < 30 ? at - 30 : at > end ? at - end : 0, -60, 60);
            if (by == 0) return;
            if (sideways) s.ScrollToHorizontalOffset(s.HorizontalOffset + by); else s.ScrollToVerticalOffset(s.VerticalOffset + by);
            s.UpdateLayout();
            MoveBand(Mouse.GetPosition(_list));
        }, Dispatcher);
        _bandTimer.Start();
        MoveBand(at);
    }

    private void MoveBand(Point at)
    {
        if (Scroller is not { } s || FindIn<ItemsPresenter>(_list) is not { } rows) return;
        // (a list scrolls one way only)
        var scrolled = s.VerticalOffset + s.HorizontalOffset - _bandScroll;
        var box = new Rect(_look.View == View.List ? new Point(_bandFrom.X - scrolled, _bandFrom.Y) : new Point(_bandFrom.X, _bandFrom.Y - scrolled), at);
        Canvas.SetLeft(_bandBox, box.X);
        Canvas.SetTop(_bandBox, box.Y);
        (_bandBox.Width, _bandBox.Height) = (box.Width, box.Height);

        // by numbers, because what is off the screen doesn't exist: from the top of the list, wherever it's scrolled to
        var top = rows.TranslatePoint(default, _list).Y;
        if (_bandRow <= 0 && FindIn<ListViewItem>(_list) is { } one) _bandRow = one.ActualHeight + one.Margin.Top + one.Margin.Bottom;
        var hit = new HashSet<Entry>(_bandBase);
        var y0 = Math.Max(0, box.Top - top + s.VerticalOffset);
        var y1 = box.Bottom - top + s.VerticalOffset;
        if (FindIn<TilePanel>(_list) is { } tiles)
        {
            var corner = tiles.TranslatePoint(default, _list);
            foreach (var i in tiles.In(Rect.Offset(box, -corner.X, -corner.Y))) hit.Add(_items[i]);
        }
        else if (Grouped)
        {
            // between groups there are heads: what counts is where the rows on the screen are
            foreach (var x in _items)
            {
                if (_list.ItemContainerGenerator.ContainerFromItem(x) is not ListViewItem { IsVisible: true } row) continue;
                var y = row.TranslatePoint(default, _list).Y;
                if (y < box.Bottom && y + row.ActualHeight > box.Top) hit.Add(x); else if ((y < 0 || y > _list.ActualHeight) && _list.SelectedItems.Contains(x)) hit.Add(x);
            }
        }
        else if (_bandRow > 0 && y1 > 0)
            for (var i = (int)(y0 / _bandRow); i <= (int)(y1 / _bandRow) && i < _items.Count; i++) hit.Add(_items[i]);

        foreach (var e in Selected) if (!hit.Remove(e)) _list.SelectedItems.Remove(e);
        foreach (var e in hit) _list.SelectedItems.Add(e);
        ShowStatus();
    }
    private double _bandRow;

    private void EndBand()
    {
        if (!_bandOn) return;
        (_bandOn, _banding, _bandRow) = (false, false, 0);
        _bandTimer?.Stop();
        _bandBox.Visibility = Visibility.Collapsed;
        _bandBase = [];
        SelectionDone();
    }

    // ---------- dragging ----------

    private DispatcherTimer? _spring;
    private string? _springTo;

    /// <summary>Files held over a folder for a moment open it.</summary>
    private void Spring(string? to)
    {
        if (to is not null && Ops.Same(to, Path)) to = null;
        if (to == _springTo) return;
        _springTo = to;
        _spring?.Stop();
        if (to is null) return;
        _spring ??= new DispatcherTimer(TimeSpan.FromSeconds(1.1), DispatcherPriority.Input, (_, _) => { _spring!.Stop(); if (_springTo is { } go) { _springTo = null; Highlight(null); CloseDropList(); Go(go); } }, Dispatcher);
        _spring.Start();
    }

    private Point? _rightDown;

    private void DragOut()
    {
        var paths = Selected.Select(e => e.Path).ToList();
        if (paths.Count == 0 || paths.Exists(Far.Binned)) return;
        // (whoever takes them moves or copies them; there is nothing to do here afterwards)
        try { DragDrop.DoDragDrop(_list, Clips.Dragged(paths), DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link); }
        catch (Exception e) { Log.Write(e, "Drag"); }
        Highlight(null);
        Spring(null);
        CloseDropList();
    }

    private ListViewItem? _lit;
    private void Highlight(ListViewItem? item)
    {
        if (_lit == item) return;
        if (_lit is not null) _lit.Tag = null;
        _lit = item;
        if (_lit is not null) _lit.Tag = "drop";
    }

    /// <summary>The folder under the mouse, or the one on the screen.</summary>
    private string? DropAt(DragEventArgs e)
    {
        var item = Above<ListViewItem>(e.OriginalSource);
        if (item?.DataContext is Entry { Folder: true } f) { Highlight(item); return f.Path; }
        Highlight(null);
        return CanTake ? Path : null;
    }

    /// <summary>Lets files be dropped on something that stands for a folder.</summary>
    /// <remarks>Held over it for a moment, files open that folder as well: in <paramref name="opens"/>, or in the pane that is in front.</remarks>
    public void HookDrop(FrameworkElement on, Func<string?> folder, Pane? opens = null, bool spring = true)
    {
        on.AllowDrop = true;
        on.DragOver += (_, e) =>
        {
            Over(e, folder());
            if (spring) (opens ?? _window.ActivePane).Spring(folder());
            if (on is Button b) b.Background = Ui.R(e.Effects == DragDropEffects.None ? "Card" : "CardHover");
        };
        // back to what it was, whatever that is by then
        var plain = on is Button x ? x.Background : null;
        void Leave() { if (spring) (opens ?? _window.ActivePane).Spring(null); if (on is Button b) b.Background = plain; }
        on.DragLeave += (_, _) => Leave();
        on.Drop += (_, e) => { Leave(); CloseDropList(); Dropped(e, folder()); };
    }

    private static void Over(DragEventArgs e, string? to)
    {
        e.Handled = true;
        e.Effects = Drops.Effect(Clips.PathsOf(e.Data), to, e.KeyStates, e.AllowedEffects);
    }

    private void Dropped(DragEventArgs e, string? to)
    {
        e.Handled = true;
        var paths = Clips.PathsOf(e.Data);
        var effect = Drops.Effect(paths, to, e.KeyStates, e.AllowedEffects);
        // what is moved here is moved by FileDeck: the other side must not delete it as well
        e.Effects = effect == DragDropEffects.Move ? DragDropEffects.None : effect;
        if (effect == DragDropEffects.None || paths is null || to is null) return;
        // with the right button Windows asks what should happen
        if (Drops.Right) { e.Effects = DragDropEffects.None; Dispatcher.BeginInvoke(() => AskDrop([.. paths], to)); return; }
        if (effect == DragDropEffects.Link) { Dispatcher.BeginInvoke(() => MakeShortcuts([.. paths], to)); return; }
        Dispatcher.BeginInvoke(() => Transfer([.. paths], to, effect == DragDropEffects.Move));
    }
}

internal static class Drops
{
    /// <summary>The last drag that passed over was held with the right button. (When it's let go, no button is down any more.)</summary>
    public static bool Right { get; private set; }

    /// <summary>As in File Explorer: on the same disk things are moved, to another they are copied; Ctrl copies, Shift moves.</summary>
    public static DragDropEffects Effect(string[]? paths, string? to, DragDropKeyStates keys, DragDropEffects allowed)
    {
        if (paths is not { Length: > 0 } || string.IsNullOrEmpty(to) || Far.Is(to) && !Far.Shell(to)) return DragDropEffects.None;
        if ((keys & (DragDropKeyStates.LeftMouseButton | DragDropKeyStates.RightMouseButton)) != 0) Right = (keys & DragDropKeyStates.RightMouseButton) != 0;
        // Alt, or Ctrl and Shift together: a shortcut
        if ((keys & DragDropKeyStates.AltKey) != 0 || (keys & DragDropKeyStates.ControlKey) != 0 && (keys & DragDropKeyStates.ShiftKey) != 0) return allowed & DragDropEffects.Link;
        // a folder can't go into itself
        if (paths.Any(p => Ops.Same(p, to) || to.StartsWith(p.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))) return DragDropEffects.None;
        var copy = (keys & DragDropKeyStates.ControlKey) != 0 || Arc.Is(paths[0])
            || (keys & DragDropKeyStates.ShiftKey) == 0 && !string.Equals(System.IO.Path.GetPathRoot(paths[0]), System.IO.Path.GetPathRoot(to), StringComparison.OrdinalIgnoreCase);
        if (!copy && (allowed & DragDropEffects.Move) == 0) copy = true;
        if (copy) return allowed & DragDropEffects.Copy;
        return !Right && paths.All(p => Ops.Same(System.IO.Path.GetDirectoryName(p), to)) ? DragDropEffects.None : DragDropEffects.Move;
    }
}
