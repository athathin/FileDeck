using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using DeckUpdates;
using FileDeck.Files;
using FileDeck.Shell;

namespace FileDeck;

/// <summary>
/// One folder on the screen: where it is, its search box, what is in it, and a line about it. A tab has one or two of these.
/// This part is about going places; the others are the list itself, what is done with files, and the start page.
/// </summary>
internal sealed partial class Pane : Border
{
    /// <summary>The start page: drives, folders, and where one has been.</summary>
    public const string Home = "";

    /// <summary>A list that can take a whole new content at once.</summary>
    private sealed class Rows(IEnumerable<Entry> all) : ObservableCollection<Entry>(all)
    {
        public void Fill(IEnumerable<Entry> all)
        {
            Items.Clear();
            foreach (var e in all) Items.Add(e);
            OnCollectionChanged(new(NotifyCollectionChangedAction.Reset));
        }
        public void Append(IEnumerable<Entry> more)
        {
            // one by one is slow only when there are many
            var list = more.ToList();
            if (list.Count < 100) { foreach (var e in list) Add(e); return; }
            foreach (var e in list) Items.Add(e);
            OnCollectionChanged(new(NotifyCollectionChangedAction.Reset));
        }
    }

    private readonly MainWindow _window;
    private readonly StackPanel _crumbs = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _address = new() { Visibility = Visibility.Collapsed, FontSize = 13, Padding = new Thickness(8, 4, 8, 4), VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBox _find = new() { Width = 170, FontSize = 13, Padding = new Thickness(8, 4, 26, 4), VerticalContentAlignment = VerticalAlignment.Center };
    private readonly Button _clear;
    private readonly WrapPanel _scope = new() { Margin = new Thickness(8, 0, 8, 6), Visibility = Visibility.Collapsed };
    private readonly TextBlock _scopeText = Ui.Muted("", 12.5, new Thickness(6, 0, 0, 0));
    private readonly RadioButton _here = new() { Content = "This folder and below" }, _everywhere = new() { Content = "The whole PC", Margin = new Thickness(6, 0, 0, 0) };
    private readonly ScrollViewer _home = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed, Focusable = false };
    private readonly StackPanel _message = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 420, Margin = new Thickness(20) };
    private readonly TextBlock _status = Ui.Muted("", 12), _free = Ui.Muted("", 12);
    private readonly Button _back, _forward, _up, _lens;
    private readonly Grid _finder;

    private readonly Stack<string> _past = new(), _future = new();
    private Rows _items = new([]);
    private CancellationTokenSource _stop = new();
    private FileSystemWatcher? _watch;
    private readonly DispatcherTimer _changed = new() { Interval = TimeSpan.FromMilliseconds(250) }, _poll = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _typed = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private long _changedSince;
    private bool _failed;

    public string Path { get; private set; } = Home;
    public bool Searching { get; private set; }
    public bool HasFolder => Path != Home && !Searching && !_failed && !Far.Is(Path);
    public string Title => Path == Home ? "Home" : Places.NameOf(Path);
    public event Action? Went, Picked;

    public Pane(MainWindow window)
    {
        _window = window;
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(10);
        SetResourceReference(BackgroundProperty, "Panel");
        SetResourceReference(BorderBrushProperty, "Panel");

        var bar = new DockPanel { Margin = new Thickness(6, 6, 6, 6) };
        var left = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 4, 0) };
        _back = Ui.IconButton(G.Back, "Back", Back, tip: "Back (Alt+Left)");
        _forward = Ui.IconButton(G.Forward, "Forward", Forward, tip: "Forward (Alt+Right)");
        _up = Ui.IconButton(G.Up, "Up one level", Up, tip: "Up one level (Alt+Up)");
        var again = Ui.IconButton(G.Refresh, "Refresh", LookAgain, tip: "Refresh (F5)");
        foreach (var b in new[] { _back, _forward, _up, again }) left.Children.Add(b);
        DockPanel.SetDock(left, Dock.Left);
        bar.Children.Add(left);

        _clear = Ui.IconButton(G.Close, "Clear the search", () => ClearSearch(), 10);
        (_clear.Width, _clear.Height, _clear.HorizontalAlignment, _clear.Visibility) = (22, 22, HorizontalAlignment.Right, Visibility.Collapsed);
        _clear.Margin = new Thickness(0, 0, 4, 0);
        var find = Ui.HintBox(_find, "Search");
        find.Children.Add(_clear);
        find.Margin = new Thickness(6, 0, 0, 0);
        DockPanel.SetDock(find, Dock.Right);
        _finder = find;
        _lens = Ui.IconButton(G.Search, "Search here", FocusSearch, tip: "Search (Ctrl+F)");
        DockPanel.SetDock(_lens, Dock.Right);
        bar.Children.Add(_lens);
        SizeChanged += (_, _) => FitSearch();
        _find.IsKeyboardFocusedChanged += (_, _) => FitSearch();
        var look = Ui.IconButton(G.View, "View and sort", () => { }, tip: "How this folder is shown (Ctrl+mouse wheel changes the size)");
        look.Click += (_, _) => Open(LookMenu(), look);
        DockPanel.SetDock(look, Dock.Right);
        bar.Children.Add(find);
        bar.Children.Add(look);

        var middle = new Grid();
        middle.Children.Add(WayBar());
        middle.Children.Add(_address);
        Ui.AutomationName(_address, "Address");
        bar.Children.Add(middle);

        _scope.Children.Add(_here);
        _scope.Children.Add(_everywhere);
        _scope.Children.Add(FilterButton("Kind", "type", [("Any kind", ""), .. Query.Kinds.Select(k => (k.Label, k.Name))]));
        _scope.Children.Add(FilterButton("Date", "dm", [("Any time", ""), ("Today", "today"), ("Yesterday", "yesterday"), ("The last 7 days", "7d"), ("The last 30 days", "30d"), ("This year", "thisyear"), ("Last year", "lastyear")]));
        _scope.Children.Add(FilterButton("Size", "size", [("Any size", ""), ("Empty", "empty"), ("Up to 100 KB", "<100kb"), ("100 KB – 10 MB", "100kb..10mb"), ("Over 10 MB", ">10mb"), ("Over 100 MB", ">100mb"), ("Over 1 GB", ">1gb")]));
        var inside = new Button { Content = "Text inside", Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Looks for words inside files: content:\"due date\"", FontSize = 12.5 };
        inside.Click += (_, _) => { Filter("content", "\"\""); _find.Focus(); _find.CaretIndex = _find.Text.Length - 1; };
        _scope.Children.Add(inside);
        _scope.Children.Add(_scopeText);
        _scopeText.VerticalAlignment = VerticalAlignment.Center;

        var center = new Grid();
        center.Children.Add(_list);
        center.Children.Add(_message);
        center.Children.Add(_home);
        center.Children.Add(_band);

        var line = new DockPanel { Margin = new Thickness(14, 5, 14, 7) };
        DockPanel.SetDock(_free, Dock.Right);
        line.Children.Add(_free);
        _status.TextWrapping = TextWrapping.NoWrap;
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
        line.Children.Add(_status);

        var all = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(_scope, Dock.Top);
        DockPanel.SetDock(_farBar, Dock.Top);
        DockPanel.SetDock(line, Dock.Bottom);
        all.Children.Add(bar);
        all.Children.Add(_farBar);
        all.Children.Add(_scope);
        all.Children.Add(line);
        all.Children.Add(center);
        Child = all;

        SetUpList();
        SetUpSearch();
        _address.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { ShowAddress(false); FocusList(); e.Handled = true; }
            else if (e.Key == Key.Enter) { e.Handled = true; Typed(_address.Text); }
        };
        _address.LostKeyboardFocus += (_, e) => { if (e.NewFocus is not System.Windows.Controls.ContextMenu and not MenuItem) ShowAddress(false); };
        _changed.Tick += (_, _) => { _changed.Stop(); Refresh(); };
        _poll.Tick += (_, _) => { if (IsVisible && _window.IsActive) Refresh(); };
        PreviewMouseDown += (_, _) => _window.Activate(this);
        GotKeyboardFocus += (_, _) => _window.Activate(this);
        Clips.Changed += OnCut;
        Theme.Changed += ShowWhere;
        _list.Visibility = Visibility.Collapsed;
        ShowHome();
        ShowWhere();
    }

    private Button FilterButton(string label, string key, (string Label, string Value)[] choices)
    {
        var b = new Button { Content = label + "  ▾", Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(6, 0, 0, 0), FontSize = 12.5 };
        Ui.AutomationName(b, "Filter: " + label);
        b.Click += (_, _) =>
        {
            var now = FilterText(key).Match(_find.Text) is { Success: true } m ? m.Value.Trim()[(key.Length + 1)..] : "";
            var menu = new ContextMenu();
            foreach (var (l, v) in choices) menu.Items.Add(Choice(l, v == now, () => Filter(key, v)));
            Open(menu, b);
        };
        return b;
    }

    private static System.Text.RegularExpressions.Regex FilterText(string key) => new($"""(?<!\S){key}:("[^"]*"?|\S*)\s*""", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>The buttons only write what one could type as well.</summary>
    internal void Filter(string key, string value)
    {
        var text = FilterText(key).Replace(_find.Text, "").TrimEnd();
        _find.Text = value.Length == 0 ? text : (text + $" {key}:{value}").TrimStart();
        _find.CaretIndex = _find.Text.Length;
    }

    /// <summary>The tab is gone: nothing may go on for it.</summary>
    public void Close()
    {
        _stop.Cancel();
        _watch?.Dispose();
        _watch = null;
        _changed.Stop();
        _poll.Stop();
        _typed.Stop();
        Clips.Changed -= OnCut;
        Theme.Changed -= ShowWhere;
        CloseDropList();
    }

    public void TagsChanged() => OnTags();

    private void OnCut() { foreach (var e in _items) e.Tell(nameof(Entry.Opacity)); }

    /// <summary>Which of two panes the keyboard and the commands belong to.</summary>
    public void Mark(bool active, bool two) => SetResourceReference(BorderBrushProperty, active && two ? "Accent" : "Panel");

    // ---------- going places ----------

    public void Go(string path, string? select = null)
    {
        path = Places.Tidy(path);
        if (path == Path && !_failed) { ClearSearch(false); Refresh(select); return; }
        _past.Push(Path);
        _future.Clear();
        Load(path, select);
    }

    /// <summary>Selects files in a folder that was just opened, if one is still there.</summary>
    public void Show(string folder, List<string> files) { if (Ops.Same(Path, Places.Tidy(folder)) && !Searching) Refresh(files); }

    /// <summary>The first folder of a new tab: there is nothing before it to go back to.</summary>
    public void Begin(string path, string? select = null) => Load(Places.Tidy(path), select);

    public void Back() => Step(_past, _future);
    public void Forward() => Step(_future, _past);

    private void Step(Stack<string> from, Stack<string> to)
    {
        if (Searching) { ClearSearch(); if (from == _past) return; }
        if (!from.TryPop(out var path)) return;
        var before = Path;
        to.Push(before);
        // coming back up, the folder one was in is the selected one
        Load(path, before != Home && Ops.Same(Places.Parent(before), path) ? before.TrimEnd('|') : null);
    }

    public void Up()
    {
        if (Searching) { ClearSearch(); return; }
        if (Path == Home) return;
        Go(Places.Parent(Path) ?? Home, Path.TrimEnd('|'));
    }

    private async void Load(string path, string? select)
    {
        ClearSearch(false);
        _stop.Cancel();
        _stop = new();
        var stop = _stop.Token;
        Watch(null);
        (Path, _failed) = (path, false);
        ShowWhere();
        _farBar.Visibility = Visibility.Collapsed;
        Went?.Invoke();
        if (path == Home)
        {
            _items = new([]);
            ShowItems();
            _message.Children.Clear();
            _list.Visibility = Visibility.Collapsed;
            ShowHome();
            return;
        }
        var look = Store.LookOf(path);
        DateTime readAt = default;
        var reading = Task.Run(() =>
        {
            if (!Far.Is(path)) readAt = Directory.GetLastWriteTimeUtc(path);
            var all = Listing.Read(path, stop);
            Listing.Arrange(all, look, stop);
            return all;
        });
        // what was there stays on the screen for a moment: mostly the new folder is ready before anybody sees a gap
        if (await Task.WhenAny(reading, Task.Delay(200)) != reading && !stop.IsCancellationRequested)
        {
            _items = new([]);
            ShowItems();
            LeaveHome();
            _status.Text = "Opening…";
        }
        try
        {
            var all = await reading;
            if (stop.IsCancellationRequested) return;
            // (a colour's files are from everywhere, like what was found)
            _sortedSearch = Far.Gathered(path);
            SetLook(look, search: Far.Gathered(path), bin: path == Far.Bin);
            _items = new(all);
            ShowItems();
            LeaveHome();
            _message.Children.Clear();
            Watch(path);
            // what came between the reading and the watching would never show
            if (!Far.Is(path) && Directory.GetLastWriteTimeUtc(path) != readAt) _changed.Start();
            Select(select is null ? [] : [select]);
            ShowStatus();
            ShowFree();
            if (!Far.Is(path) && (!Paths.TestCopy || _window.IsVisible)) Store.Visited(path);
            ShowFarBar();
            MeasureFolders();
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (!stop.IsCancellationRequested) { Failed(path, e); }
        catch { }
    }

    private void Failed(string path, Exception e)
    {
        _failed = true;
        _items = new([]);
        ShowItems();
        (_home.Visibility, _list.Visibility) = (Visibility.Collapsed, Visibility.Collapsed);
        (_status.Text, _free.Text) = ("", "");
        var (title, text) = e switch
        {
            UnauthorizedAccessException => ("Windows doesn't let you in here", "This folder can only be opened by an administrator, or by the user it belongs to."),
            LockedException => ("This archive is locked", "It opens with its password."),
            DirectoryNotFoundException or DriveNotFoundException => ("This folder isn't there", "It may have been moved, renamed or deleted, or its drive isn't connected."),
            _ => ("This folder couldn't be opened", e.Message)
        };
        List<Button> ways = [Ui.Button(G.Refresh, "Try again", () => Load(path, null))];
        if (Arc.Is(path)) { if (Run.Deck("PackDeck") is { } pack) ways.Add(Ui.Button(G.Zip, "Open in PackDeck", () => Run.Tell(pack, Arc.FileOf(path)))); }
        else ways.Add(Ui.Button(G.Window, "Open in File Explorer", () => Run.Explorer(path)));
        Say(title, text, [.. ways]);
    }

    private void LeaveHome() => (_home.Visibility, _list.Visibility) = (Visibility.Collapsed, Visibility.Visible);

    /// <summary>A few words in the middle of an empty list.</summary>
    private void Say(string title, string text, params Button[] buttons)
    {
        _message.Children.Clear();
        var head = Ui.Heading(title, 15);
        var body = Ui.Muted(text, margin: new Thickness(0, 6, 0, 0));
        head.TextAlignment = body.TextAlignment = TextAlignment.Center;
        _message.Children.Add(head);
        if (text.Length > 0) _message.Children.Add(body);
        if (buttons.Length == 0) return;
        var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };
        foreach (var b in buttons) { b.Margin = new Thickness(4); row.Children.Add(b); }
        _message.Children.Add(row);
    }

    /// <summary>An address somebody typed or pasted.</summary>
    private void Typed(string text)
    {
        text = Environment.ExpandEnvironmentVariables(text.Trim().Trim('"'));
        ShowAddress(false);
        if (text.Length == 0) { FocusList(); return; }
        if (text.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) || text.StartsWith("::", StringComparison.Ordinal)) { GoShell(text); return; }
        if (text.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(text, UriKind.Absolute, out var uri)) text = uri.LocalPath;
        if (!System.IO.Path.IsPathFullyQualified(text) && Path != Home && !Far.Is(Path)) text = System.IO.Path.Combine(Path, text);
        if (Arc.Find(text) is { } packed) Go(packed);
        else if (File.Exists(text)) Go(System.IO.Path.GetDirectoryName(text)!, text);
        else if (System.IO.Path.IsPathFullyQualified(text)) Go(text);
        else Dialog.Tell(_window, "No such folder", $"\"{text}\" isn't an address on this PC.");
    }

    /// <summary>"shell:Downloads" and the like: a folder of the disk where it is one.</summary>
    private async void GoShell(string text)
    {
        if (text.Equals("shell:RecycleBinFolder", StringComparison.OrdinalIgnoreCase)) { Go(Far.Bin); return; }
        if (text.Equals("shell:MyComputerFolder", StringComparison.OrdinalIgnoreCase)) { Go(Home); return; }
        if (text.Equals("shell:NetworkPlacesFolder", StringComparison.OrdinalIgnoreCase)) { Go(Far.Network); return; }
        try { Go(await Com.Apart(() => Com.Item<IShellItem>(text).GetDisplayName(0x80028000))); }
        catch { Dialog.Tell(_window, "No such folder", $"Windows knows no place called \"{text}\"."); }
    }

    public void EditAddress()
    {
        _address.Text = Path is Far.Phones || Far.Shell(Path) ? "" : Arc.Is(Path) ? Arc.Plain(Path) : Path;
        ShowAddress(true);
        _address.Focus();
        _address.SelectAll();
    }

    private void ShowAddress(bool on)
    {
        _address.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        ((FrameworkElement)((Grid)_address.Parent).Children[0]).Visibility = on ? Visibility.Hidden : Visibility.Visible;
    }

    // ---------- keeping up ----------

    private void Watch(string? path)
    {
        _watch?.Dispose();
        _watch = null;
        _poll.Stop();
        _changed.Stop();
        if (path is null) return;
        if (path == Far.Bin || Library.Is(path)) { _poll.Start(); return; }   // (they are in several places)
        if (Far.Is(path)) return;
        try
        {
            // a watched stick can't be ejected, so those are looked at now and then instead
            if (Places.KindOf(path) is DriveType.Removable or DriveType.CDRom) { _poll.Start(); return; }
            var w = new FileSystemWatcher(path)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite | NotifyFilters.Attributes,
                InternalBufferSize = 32 * 1024
            };
            void Soon() => Dispatcher.BeginInvoke(() =>
            {
                if (_watch != w) return;
                // a file that keeps growing is shown now and then, and not only when it's done
                if (!_changed.IsEnabled) _changedSince = Environment.TickCount64;
                else if (Environment.TickCount64 - _changedSince > 1500) return;
                _changed.Stop();
                _changed.Start();
            });
            w.Created += (_, _) => Soon();
            w.Deleted += (_, _) => Soon();
            w.Changed += (_, _) => Soon();
            w.Renamed += (_, _) => Soon();
            w.Error += (_, _) => Dispatcher.BeginInvoke(() =>
            {
                if (_watch != w) return;
                if (Directory.Exists(path)) { Watch(path); Refresh(); }
                else Gone();
            });
            w.EnableRaisingEvents = true;
            _watch = w;
        }
        catch (Exception e)
        {
            Log.Write(e, "Watch");
            _poll.Start();
        }
    }

    /// <summary>The folder on the screen was deleted or renamed: go to what is left of the way to it.</summary>
    private void Gone()
    {
        var at = Path;
        while (at is not null && !Far.Is(at) && !Directory.Exists(at)) at = Places.Parent(at);
        Load(at ?? Home, null);
    }

    /// <summary>The button and F5: everything here is read anew, also what a search found and how large the folders are.</summary>
    public void LookAgain()
    {
        if (Searching) { StartSearch(); return; }
        foreach (var e in _items) Sizes.Remove(e.Path);
        Refresh();
        if (HasFolder) MeasureFolders();
    }

    /// <summary>Reads the folder again and changes only what is different, so the selection and the place in the list stay.</summary>
    public async void Refresh(params IEnumerable<string?> select)
    {
        var wanted = select.OfType<string>().ToList();
        if (Path == Home) { if (!Searching) ShowHome(); return; }
        if (Searching) return;
        if (_failed) { Load(Path, wanted.FirstOrDefault()); return; }
        var (path, stop) = (Path, _stop.Token);
        try
        {
            var sort = _look.Sort;
            var now = await Task.Run(() =>
            {
                var all = Listing.Read(path, stop);
                if (Facts.Read(sort)) Facts.Fill(all, stop);
                return all;
            });
            if (stop.IsCancellationRequested || Searching || path != Path) return;
            Merge(now);
            if (wanted.Count > 0) Select(wanted);
            ShowStatus();
            ShowFree();
            if (now.Exists(e => e.Folder)) MeasureFolders();
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (stop.IsCancellationRequested || path != Path) return;
            if (Far.Shell(path)) Load(Far.Phones, null); else if (!Far.Is(path) && !Directory.Exists(path)) Gone(); else Failed(path, e);
        }
    }

    private void Merge(List<Entry> now)
    {
        var order = Listing.Order(_look);
        var fresh = now.ToDictionary(e => e.Path, StringComparer.Ordinal);
        var known = new HashSet<string>(StringComparer.Ordinal);
        var (gone, moved) = (new List<Entry>(), new List<Entry>());
        foreach (var e in _items)
        {
            if (!fresh.TryGetValue(e.Path, out var f) || f.Folder != e.Folder) { gone.Add(e); continue; }
            known.Add(e.Path);
            if (e.Take(f) && (_look.Sort is SortBy.Modified or SortBy.Size || Facts.Read(_look.Sort))) moved.Add(e);
        }
        var added = now.Where(e => !known.Contains(e.Path)).ToList();
        if (gone.Count + added.Count + moved.Count > 150)
        {
            var chosen = Selected.Select(e => e.Path).ToList();
            var all = _items.Except(gone).Concat(added).ToList();
            all.Sort(order);
            _items.Fill(all);
            Select(chosen, scroll: false);
            return;
        }
        foreach (var e in gone) _items.Remove(e);
        foreach (var e in added) _items.Insert(Listing.PlaceOf(_items, e, order), e);
        foreach (var e in moved)
        {
            var from = _items.IndexOf(e);
            var to = _items.TakeWhile(x => x == e || order(x, e) < 0).Count(x => x != e);
            if (from != to) _items.Move(from, to);
        }
    }

    // ---------- the line below ----------

    private void ShowStatus()
    {
        if (Path == Home && !Searching) { _status.Text = _free.Text = ""; return; }
        var chosen = Selected;
        var text = Fmt.Items(_items.Count);
        if (chosen.Count > 0)
        {
            text += $"  ·  {chosen.Count:N0} selected";
            if (chosen.Any(e => !e.Folder)) text += "  ·  " + Fmt.Size(chosen.Sum(e => e.Size));
        }
        _status.Text = text;
        if (Searching || _failed) return;
        if (_items.Count > 0) _message.Children.Clear();
        else if (_message.Children.Count == 0 && NothingHere() is var (title, words)) Say(title, words);
    }

    private async void ShowFree()
    {
        var path = Path;
        var text = await Task.Run(() =>
        {
            if (Far.Is(path)) return "";
            try { return System.IO.Path.GetPathRoot(path) is { Length: > 0 } r && !r.StartsWith(@"\\") ? Fmt.Size(new DriveInfo(r).AvailableFreeSpace) + " free" : ""; }
            catch { return ""; }
        });
        if (path == Path) _free.Text = Searching ? "" : text;
    }

    // ---------- searching ----------

    private CancellationTokenSource _searchStop = new();

    private void SetUpSearch()
    {
        _here.GroupName = _everywhere.GroupName = Guid.NewGuid().ToString("N");
        _here.IsChecked = true;
        _here.Click += (_, _) => StartSearch();
        _everywhere.Click += (_, _) => StartSearch();
        _find.TextChanged += (_, _) =>
        {
            _clear.Visibility = _find.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _typed.Stop();
            if (_find.Text.Trim().Length == 0) { if (Searching) ClearSearch(focus: false); }
            else _typed.Start();
        };
        _find.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { ClearSearch(); e.Handled = true; }
            else if (e.Key is Key.Down or Key.Enter)
            {
                e.Handled = true;
                if (_typed.IsEnabled) StartSearch();
                if (_items.Count == 0) return;
                if (_list.SelectedIndex < 0) _list.SelectedIndex = 0;
                FocusList();
            }
        };
        _typed.Tick += (_, _) => StartSearch();
    }

    /// <summary>In a narrow pane the box waits behind a button, so that the address has room.</summary>
    private void FitSearch()
    {
        var box = ActualWidth is 0 or > 560 || _find.IsKeyboardFocused || _find.Text.Length > 0;
        _finder.Visibility = box ? Visibility.Visible : Visibility.Collapsed;
        _lens.Visibility = box ? Visibility.Collapsed : Visibility.Visible;
    }

    public void FocusSearch()
    {
        (_finder.Visibility, _lens.Visibility) = (Visibility.Visible, Visibility.Collapsed);
        _find.Focus();
        _find.SelectAll();
    }

    /// <summary>For the pictures a test copy takes of itself.</summary>
    internal void SearchFor(string text) { _find.Text = text; StartSearch(); }

    private async void StartSearch()
    {
        _typed.Stop();
        var query = new Query(_find.Text);
        if (query.Empty) return;
        _searchStop.Cancel();
        _searchStop = new();
        var stop = _searchStop.Token;
        if (!Searching)
        {
            Searching = true;
            Watch(null);
            _scope.Visibility = Visibility.Visible;
            if (_failed || Path == Home) _everywhere.IsChecked = true;
            _here.IsEnabled = Path != Home;
            _farBar.Visibility = Visibility.Collapsed;
        }
        var everywhere = _everywhere.IsChecked == true || Path == Home;
        LeaveHome();
        _message.Children.Clear();
        _items = new([]);
        ShowItems();
        _free.Text = "";
        SetLook(new Look(_look.View, Columns: _look.Columns), search: true);
        _status.Text = _scopeText.Text = "Searching…";
        Went?.Invoke();

        var (text, path) = (_find.Text.Trim(), Path);
        var link = new Progress<List<Entry>>(some =>
        {
            if (stop.IsCancellationRequested) return;
            if (!everywhere && !Far.Is(path)) foreach (var e in some) e.Root = path;
            _items.Append(some);
            ShowStatus();
        });
        void Found(List<Entry> some) => ((IProgress<List<Entry>>)link).Report(some);
        try
        {
            var note = await Task.Run(() =>
            {
                if (!everywhere && Far.Is(path))
                {
                    // there it is only what is on the page
                    Found([.. (Arc.Is(path) ? Arc.Below(path) : Listing.Read(path, stop)).Where(e => query.Fits(e) && !query.Inside).Take(Search.Most)]);
                    return Arc.Is(path) ? "In this archive" : "Only what is right here";
                }
                if (everywhere) return Search.Everywhere(query, text, Found, stop);
                return Search.Below([path], query, Found, stop) ? "" : $"Only the first {Search.Most:N0} are shown";
            });
            // what was found last is still on its way through the window's queue
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
            if (stop.IsCancellationRequested) return;
            _scopeText.Text = query.Problem is { } p ? $"\"{p}\" isn't a filter FileDeck knows" : note;
            ShowStatus();
            if (_items.Count == 0) Say("Nothing found", query.Plain ? $"No name {(everywhere ? "on this PC" : "in here")} has \"{text}\" in it." : $"Nothing {(everywhere ? "on this PC" : "in here")} fits \"{text}\".");
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Log.Write(e, "Search"); _scopeText.Text = "The search failed."; }
    }

    private void ClearSearch() => ClearSearch(true);

    private void ClearSearch(bool reload = true, bool focus = true)
    {
        _typed.Stop();
        _searchStop.Cancel();
        if (!Searching) { if (_find.Text.Length > 0) _find.Text = ""; if (reload && focus) FocusList(); return; }
        Searching = false;
        _find.Text = "";
        _here.IsChecked = true;
        _scope.Visibility = Visibility.Collapsed;
        if (!reload) return;
        Load(Path, null);
        if (focus) FocusList();
    }
}
