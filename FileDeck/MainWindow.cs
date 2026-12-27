using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeckUpdates;
using FileDeck.Files;
using FileDeck.Shell;

namespace FileDeck;

/// <summary>The window: tabs on top, the places on the left, one or two folders in the middle, the preview on the right.</summary>
internal sealed partial class MainWindow : Window
{
    private readonly List<Tab> _tabs = [];
    private Tab _tab = null!;
    private readonly StackPanel _strip = new() { Orientation = Orientation.Horizontal };
    private readonly StackPanel _side = new() { Margin = new Thickness(8, 2, 4, 8) };
    private readonly Grid _body = new(), _panes = new();
    private readonly ColumnDefinition _sideColumn = new() { MinWidth = 150, MaxWidth = 400 }, _previewColumn = new() { MinWidth = 0, MaxWidth = 900 };
    private readonly GridSplitter _previewSplit;
    private readonly Preview _preview;
    private readonly JobsBar _jobs;
    private readonly Border _toast = new();
    private readonly DispatcherTimer _toastEnd = new() { Interval = TimeSpan.FromSeconds(6) }, _devices = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private readonly Button _splitButton, _previewButton, _compareButton;

    public MainWindow(IReadOnlyList<SavedTab> tabs, int current, string? select = null)
    {
        var s = Store.Current;
        Title = "FileDeck";
        (MinWidth, MinHeight) = (640, 420);
        (Width, Height) = (Math.Max(MinWidth, s.Width), Math.Max(MinHeight, s.Height));
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (s.Maximized) WindowState = WindowState.Maximized;
        SetResourceReference(BackgroundProperty, "Bg");
        SetResourceReference(ForegroundProperty, "Text");
        FontFamily = new FontFamily("Segoe UI");
        UseLayoutRounding = true;
        Focusable = true;   // on the start page nothing else has the keyboard
        FocusVisualStyle = null;
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/FileDeck;component/Assets/icon.ico"));
        SourceInitialized += (_, _) =>
        {
            Theme.TitleBar(this);
            Pictures.Scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(Messages);
        };
        DpiChanged += (_, e) => Pictures.Scale = e.NewDpi.DpiScaleX;

        _preview = new Preview(this);
        var top = new DockPanel { Margin = new Thickness(8, 8, 8, 6) };
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        _splitButton = Ui.IconButton(G.Split, "Two folders side by side", ToggleSplit, tip: "Two folders side by side (Ctrl+E)");
        _previewButton = Ui.IconButton(G.Preview, "Preview", TogglePreview, tip: "Preview of the selected file (Alt+P). Space shows it large.");
        _compareButton = Ui.IconButton(G.Sync, "Compare the two folders", CompareSides, tip: "Compare the two folders, and make them alike (F8)");
        right.Children.Add(_compareButton);
        right.Children.Add(_splitButton);
        right.Children.Add(_previewButton);
        right.Children.Add(Ui.IconButton(G.Settings, "Settings", OpenSettings, tip: "Settings"));
        DockPanel.SetDock(right, Dock.Right);
        top.Children.Add(right);
        top.Children.Add(TabBar());

        _sideColumn.Width = new GridLength(Math.Clamp(s.SidebarWidth, 150, 400));
        _body.ColumnDefinitions.Add(_sideColumn);
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _body.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = 260 });
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _body.ColumnDefinitions.Add(_previewColumn);
        void Put(UIElement e, int column) { Grid.SetColumn(e, column); _body.Children.Add(e); }
        var side = new ScrollViewer { Content = _side, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Background = Brushes.Transparent };
        // a folder dropped beside the names is pinned
        side.AllowDrop = true;
        side.DragOver += (_, e) => { e.Handled = true; e.Effects = Folders(e).Count > 0 ? DragDropEffects.Link : DragDropEffects.None; };
        side.Drop += (_, e) => { e.Handled = true; foreach (var f in Folders(e)) Pin(f, true); };
        Put(side, 0);
        Put(Splitter(), 1);
        Put(_panes, 2);
        _previewSplit = Splitter();
        Put(_previewSplit, 3);
        Put(_preview, 4);
        _body.Margin = new Thickness(0, 0, 8, 8);

        _toast.CornerRadius = new CornerRadius(10);
        _toast.BorderThickness = new Thickness(1);
        _toast.Padding = new Thickness(14, 8, 8, 8);
        _toast.HorizontalAlignment = HorizontalAlignment.Center;
        _toast.VerticalAlignment = VerticalAlignment.Bottom;
        _toast.Margin = new Thickness(0, 0, 0, 44);
        _toast.Visibility = Visibility.Collapsed;
        _toast.SetResourceReference(Border.BackgroundProperty, "Card");
        _toast.SetResourceReference(Border.BorderBrushProperty, "Line");
        _toastEnd.Tick += (_, _) => { _toastEnd.Stop(); _toast.Visibility = Visibility.Collapsed; };

        var all = new Grid();
        all.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        all.RowDefinitions.Add(new RowDefinition());
        all.Children.Add(top);
        Grid.SetRow(_body, 1);
        Grid.SetRow(_toast, 1);
        all.Children.Add(_body);
        all.Children.Add(_toast);
        _jobs = new JobsBar(this);
        Grid.SetRow(_jobs, 1);
        all.Children.Add(_jobs);
        Content = all;

        foreach (var t in tabs.Count > 0 ? tabs : [new SavedTab(Pane.Home)]) _tabs.Add(Make(t, select));
        Show(_tabs[Math.Clamp(current, 0, _tabs.Count - 1)]);
        ShowPreview();
        ShowSide();
        FillSide();

        PreviewKeyDown += Keys;
        PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton is not (MouseButton.XButton1 or MouseButton.XButton2)) return;
            e.Handled = true;
            if (e.ChangedButton == MouseButton.XButton1) _tab.Active.Back(); else _tab.Active.Forward();
        };
        Activated += (_, _) => Clips.Look();
        _devices.Tick += (_, _) => { _devices.Stop(); DrivesChanged(); };
        Activated += (_, _) => InFrontSince = Environment.TickCount64;
        Theme.Changed += OnTheme;
        Tags.Changed += OnTags;
        Closing += (_, e) =>
        {
            if (Job.Now.Count > 0 && Application.Current.Windows.OfType<MainWindow>().Count() == 1
                && !Dialog.Confirm(this, "Stop what is still going on?", "Files are being copied, moved or deleted. What is done stays as it is.", "Stop and close")) { e.Cancel = true; return; }
            foreach (var j in Application.Current.Windows.OfType<MainWindow>().Count() == 1 ? Job.Now : []) j.Stop();
            Save();
        };
        Closed += (_, _) =>
        {
            Theme.Changed -= OnTheme;
            Tags.Changed -= OnTags;
            foreach (var t in _tabs) t.Close();
        };
    }

    private GridSplitter Splitter()
    {
        var g = new GridSplitter { Width = 8, HorizontalAlignment = HorizontalAlignment.Center, Background = Brushes.Transparent, Focusable = false, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
        g.DragCompleted += (_, _) => SaveWidths();
        return g;
    }

    private static List<string> Folders(DragEventArgs e) => e.Data.GetData(DataFormats.FileDrop) is string[] all ? [.. all.Where(Directory.Exists)] : [];

    private IntPtr Messages(IntPtr window, int message, IntPtr w, IntPtr l, ref bool handled)
    {
        // a drive was plugged in or taken out
        if (message == 0x219) { _devices.Stop(); _devices.Start(); }
        // a sideways wheel isn't one of WPF's
        return IntPtr.Zero;
    }

    private void DrivesChanged()
    {
        FillSide();
        _jobs.LookAgain();
        foreach (var p in All()) if (p.Path is Pane.Home or Far.Phones) p.Refresh();
    }

    private IEnumerable<Pane> All() => _tabs.SelectMany(t => t.Right is null ? new[] { t.Left } : [t.Left, t.Right]);

    private void OnTheme()
    {
        foreach (var p in All()) p.Repaint();
        FillSide();
        ShowTabs();
        _preview.Again();
    }

    // ---------- the places on the left ----------

    private string _sideOf = "";
    private int _sideTurn;

    private async void FillSide()
    {
        var turn = ++_sideTurn;
        var disks = await Task.Run(Places.Disks);
        if (turn != _sideTurn) return;
        var pins = Store.Current.Pins ??= [];
        var at = _tab.Active.Searching ? "?" : _tab.Active.Path;
        var state = string.Join('|', [Theme.IsLight.ToString(), at, .. pins, "|", .. _shelf, "|", .. disks.Select(d => d.Name), "|", Tags.Used.ToString()]);
        if (state == _sideOf) return;
        _sideOf = state;
        _side.Children.Clear();
        _side.Children.Add(Place(G.Home, "Home", Pane.Home, at));
        Head("Pinned");
        foreach (var p in pins) _side.Children.Add(Place(Places.Glyph(p), Places.NameOf(p), p, at, pinned: true));
        FillShelf();
        Head("Drives");
        foreach (var d in disks)
        {
            var b = Place(Places.Glyph(d.Path), d.Name, d.Path, at);
            if (DriveItems(d).ToList() is { Count: > 0 } more) { b.ContextMenu.Items.Add(new Separator()); foreach (var i in more) b.ContextMenu.Items.Add(i); }
            _side.Children.Add(d.Kind == DriveType.Removable ? WithEject(b, d) : b);
        }
        FillTags(at);
        Head("Elsewhere");
        foreach (var p in new[] { Far.Bin, Library.All, Far.Phones, Far.Network }) _side.Children.Add(Place(Far.Glyph(p), Far.NameOf(p), p, at));
    }

    private void Head(string text)
    {
        var t = Ui.Muted(text, 11.5, new Thickness(10, 12, 0, 4));
        t.FontWeight = FontWeights.SemiBold;
        _side.Children.Add(t);
    }

    private static Button SideButton(string glyph, string name)
    {
        var row = new DockPanel();
        var icon = Ui.Glyph(glyph, 14, Ui.R("Muted"));
        icon.Margin = new Thickness(0, 0, 10, 0);
        row.Children.Add(icon);
        row.Children.Add(new TextBlock { Text = name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        var b = new Button { Content = row, Padding = new Thickness(10, 6, 8, 6), Margin = new Thickness(0, 0, 0, 1), Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Stretch, Focusable = false };
        Ui.AutomationName(b, name);
        return b;
    }

    private Button Place(string glyph, string name, string path, string at, bool pinned = false)
    {
        var b = SideButton(glyph, name);
        if (Ops.Same(path, at)) b.SetResourceReference(BackgroundProperty, "Card");
        b.ToolTip = path.Length > 0 && !Far.Is(path) ? path : null;
        b.Click += (_, _) => _tab.Active.Go(path);
        b.PreviewMouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { e.Handled = true; NewTab(path, show: false); } };
        // what is dropped on the bin is deleted
        if (path == Far.Bin)
        {
            b.AllowDrop = true;
            b.DragOver += (_, e) => { e.Handled = true; e.Effects = Clips.PathsOf(e.Data) is { Length: > 0 } ? DragDropEffects.Move : DragDropEffects.None; };
            b.Drop += (_, e) => { e.Handled = true; e.Effects = DragDropEffects.None; if (Clips.PathsOf(e.Data) is { } all) Dispatcher.BeginInvoke(() => _tab.Active.Delete([.. all.Select(Entry.At).OfType<Entry>()], false)); };
        }
        else if (!Far.Is(path)) _tab.Active.HookDrop(b, () => path);
        var m = new ContextMenu();
        m.Items.Add(Ui.Item("Open in a new tab", () => NewTab(path), G.Add));
        m.Items.Add(Ui.Item("Open beside this one", () => Beside(path), G.Split));
        if (pinned)
        {
            var i = Store.Current.Pins!.IndexOf(path);
            m.Items.Add(new Separator());
            m.Items.Add(Ui.Item("Move up", () => MovePin(i, i - 1), G.Up, enabled: i > 0));
            m.Items.Add(Ui.Item("Move down", () => MovePin(i, i + 1), G.Down, enabled: i < Store.Current.Pins.Count - 1));
            m.Items.Add(Ui.Item("Unpin", () => Pin(path, false), G.Unpin));
        }
        b.ContextMenu = m;
        return b;
    }

    public void Pin(string path, bool on)
    {
        Store.Update(s =>
        {
            var pins = s.Pins ??= [];
            var i = pins.FindIndex(p => Ops.Same(p, path));
            if (on && i < 0) pins.Add(path); else if (!on && i >= 0) pins.RemoveAt(i);
        });
        FillSide();
    }

    private void MovePin(int from, int to)
    {
        Store.Update(s => (s.Pins![from], s.Pins[to]) = (s.Pins[to], s.Pins[from]));
        FillSide();
    }

    // ---------- the preview, and words at the bottom ----------

    private void TogglePreview()
    {
        Store.Update(s => s.PreviewOpen = !s.PreviewOpen);
        ShowPreview();
    }

    private void ShowPreview()
    {
        var on = Store.Current.PreviewOpen;
        _previewColumn.Width = on ? new GridLength(Math.Clamp(Store.Current.PreviewWidth, 200, 900)) : new GridLength(0);
        _previewColumn.MinWidth = on ? 200 : 0;
        _preview.Visibility = _previewSplit.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        ((TextBlock)_previewButton.Content).SetResourceReference(TextBlock.ForegroundProperty, on ? "Accent" : "Text");
        _preview.Show(_tab.Active);
    }

    public void HidePreview() => _preview.Clear();
    public void PreviewAgain() => _preview.Again();
    /// <summary>What is written over the lower part of the preview: a document there would cover it.</summary>
    public void OverPreview(double height) => _preview.Room = height;

    /// <summary>The front one of the two.</summary>
    public Pane ActivePane => _tab.Active;
    public long InFrontSince { get; private set; }
    public void Quiet() { _toastEnd.Stop(); _toast.Visibility = Visibility.Collapsed; }

    public void Say(string text, bool undo = false)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock { Text = text, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 8, 4), MaxWidth = 520, TextTrimming = TextTrimming.CharacterEllipsis });
        if (undo && Ops.NextUndo is not null)
        {
            var b = Ui.Button(G.Undo, "Undo", Undo);
            b.Focusable = false;
            row.Children.Add(b);
        }
        _toast.Child = row;
        _toast.Visibility = Visibility.Visible;
        _toastEnd.Stop();
        _toastEnd.Start();
    }

    public async void Undo()
    {
        var what = Ops.NextUndo;
        if (what is null) { Say("There is nothing to undo."); return; }
        var r = await Ops.Undo(new WindowInteropHelper(this).Handle);
        if (r is null) return;
        foreach (var p in All()) if (p != _tab.Active) p.Refresh();
        _tab.Active.Refresh(r.There);
        Say(r.Done ? "Undone: " + what : "Not all of it could be undone: " + what);
    }

    public async void Redo()
    {
        var what = Ops.NextRedo;
        if (what is null || await Ops.Redo(new WindowInteropHelper(this).Handle) is not { } r) { Say("There is nothing to do again."); return; }
        foreach (var p in All()) if (p != _tab.Active) p.Refresh();
        _tab.Active.Refresh(r.There);
        Say(r.Done ? "Done again: " + what : "Not all of it could be done again: " + what, undo: r.Steps.Count > 0);
    }

    private void ToggleSide()
    {
        Store.Update(s => s.SidebarOff = !s.SidebarOff);
        ShowSide();
    }

    private void ShowSide()
    {
        var on = !Store.Current.SidebarOff;
        _sideColumn.MinWidth = on ? 150 : 0;
        _sideColumn.Width = new GridLength(on ? Math.Clamp(Store.Current.SidebarWidth, 150, 400) : 0);
        _body.Margin = new Thickness(on ? 0 : 4, 0, 8, 8);
    }

    private void Look(Pane p) { if (p.Selected.Count > 0) new QuickLook(this, p).Show(); }

    private void ToOther(Pane p, bool move)
    {
        if (Other(p) is not { CanTake: true } o) { Say("Show two folders side by side first (Ctrl+E)."); return; }
        if (p.Selected is { Count: > 0 } all) p.Transfer([.. all.Select(x => x.Path)], o.Path, move);
    }

    private void Commands()
    {
        var p = _tab.Active;
        var some = p.Selected.Count > 0;
        var all = new List<Palette.Item>();
        void Add(string name, string? keys, string glyph, Action act, bool when = true) { if (when) all.Add(new(name, keys, glyph, act)); }
        Add("Undo: " + Ops.NextUndo, "Ctrl+Z", G.Undo, Undo, Ops.NextUndo is not null);
        Add("Redo: " + Ops.NextRedo, "Ctrl+Y", G.Redo, Redo, Ops.NextRedo is not null);
        Add("New folder", "Ctrl+Shift+N", G.NewFolder, () => p.NewThing(true), p.HasFolder);
        Add("New text document", null, G.Text, () => p.NewThing(false), p.HasFolder);
        Add("Move the selected to a new folder", "Ctrl+Alt+N", G.NewFolder, p.GatherThem, some && p.HasFolder);
        Add("Quick look", "Space", G.Preview, () => Look(p), some);
        Add("Rename", "F2", G.Rename, p.Rename, some);
        Add("Delete", "Del", G.Delete, () => p.Delete(false), some);
        Add("Delete for good", "Shift+Del", G.Delete, () => p.Delete(true), some);
        Add("Copy as path", "Ctrl+Shift+C", G.Text, p.CopyPaths);
        Add("Paste", "Ctrl+V", G.Paste, () => p.Paste(), p.HasFolder);
        Add("Paste as shortcut", null, G.Link, p.PasteShortcut, p.HasFolder && Clips.HasFiles);
        Add("Copy to the other side", "F7", G.Forward, () => ToOther(p, false), some && _tab.Right is not null);
        Add("Move to the other side", "Shift+F7", G.Forward, () => ToOther(p, true), some && _tab.Right is not null);
        Add("Select all", "Ctrl+A", G.Check, p.SelectAll);
        Add("Invert the selection", "Ctrl+Shift+I", G.Check, p.Invert);
        Add("Search", "Ctrl+F", G.Search, p.FocusSearch);
        Add("Type an address", "Ctrl+L", G.Folder, p.EditAddress);
        Add("Refresh", "F5", G.Refresh, p.LookAgain);
        Add("Edit details", null, G.Edit, () => p.EditDetails(p.Selected[0]), p.Selected is [var x] && Facts.Editable(x));
        Add("Give a network folder a drive letter", null, G.Plug, () => ConnectDrive());
        Add("Show or hide boxes to tick", null, G.Check, ToggleTicks);
        Add("New tab", "Ctrl+T", G.Add, () => NewTab(Pane.Home));
        Add("Open the closed tab again", "Ctrl+Shift+T", G.History, Reopen, _closed.Count > 0);
        Add("New window", "Ctrl+N", G.Window, () => App.NewWindow(p.Path));
        Add(_tab.Right is null ? "Two folders side by side" : "One folder only", "Ctrl+E", G.Split, ToggleSplit);
        Add("Show or hide the preview", "Alt+P", G.Preview, TogglePreview);
        Add("Show or hide the side", "Ctrl+B", G.PaneOpen, ToggleSide);
        Add("Show or hide hidden files", "Ctrl+H", G.View, ToggleHidden);
        foreach (var (i, name) in new[] { "Details", "Medium icons", "Large icons", "Extra large icons", "List", "Small icons" }.Index()) Add("View: " + name, "Ctrl+Shift+" + (i + 1), G.View, () => p.SetView(i));
        Add("Compare the two folders", "F8", G.Sync, CompareSides, _tab.Right is not null);
        Add("Find duplicates in here", null, G.Twins, () => new DupesWindow(this, p.Path).Show(), p.HasFolder);
        Add("Show or hide how large folders are", null, G.Pie, ToggleSizes);
        foreach (var (i, (name, _)) in Tags.All.Index()) Add("Colour: " + name, "Ctrl+Alt+" + (i + 1), G.Tag, () => p.Colour(1 << i), some);
        Add("Open a terminal here", null, G.Terminal, () => Run.Terminal(p.Path), p.HasFolder);
        Add("Open in File Explorer", null, G.Window, () => Run.Explorer(p.Path), p.HasFolder);
        Add("Put on the shelf", "Ctrl+Shift+S", G.Add, () => ToShelf(p.Selected.Select(x => x.Path)), some);
        Add("Keep these tabs as a workspace", null, G.Save, SaveWorkspace);
        foreach (var name in Store.Current.Workspaces.Keys.Order())
        {
            Add("Open workspace: " + name, null, G.Window, () => OpenWorkspace(name));
            Add("Forget workspace: " + name, null, G.Close, () => ForgetWorkspace(name));
        }
        Add("Settings", null, G.Settings, OpenSettings);
        foreach (var f in (Store.Current.Pins ?? []).Concat(Store.Current.Recent).Distinct(StringComparer.OrdinalIgnoreCase)) Add($"Go to {Places.NameOf(f)}  –  {f}", null, Places.Glyph(f), () => p.Go(f));
        Palette.Ask(this, all);
    }

    // ---------- the keyboard ----------

    private void Keys(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var m = Keyboard.Modifiers;
        var ctrl = m == ModifierKeys.Control;
        var both = m == (ModifierKeys.Control | ModifierKeys.Shift);
        var none = m == ModifierKeys.None;
        var alt = m == ModifierKeys.Alt;
        var p = _tab.Active;

        // these work from anywhere, also from a box
        Action? act = key switch
        {
            Key.T when ctrl => () => NewTab(Pane.Home),
            Key.T when both => Reopen,
            Key.W when ctrl => () => CloseTab(_tab),
            Key.F4 when ctrl => () => CloseTab(_tab),
            Key.PageDown when ctrl => () => NextTab(1),
            Key.PageUp when ctrl => () => NextTab(-1),
            Key.N when ctrl => () => App.NewWindow(p.Path),
            Key.Tab when ctrl || both => () => NextTab(both ? -1 : 1),
            >= Key.D1 and <= Key.D9 when ctrl && key - Key.D1 < _tabs.Count => () => Show(_tabs[key - Key.D1]),
            Key.L when ctrl => p.EditAddress,
            Key.D when alt => p.EditAddress,
            Key.F when ctrl => p.FocusSearch,
            Key.F3 when none => p.FocusSearch,
            Key.E when ctrl => ToggleSplit,
            Key.H when ctrl => ToggleHidden,
            Key.B when ctrl => ToggleSide,
            Key.P when both => Commands,
            Key.P when alt => TogglePreview,
            Key.F5 when none => p.LookAgain,
            Key.Left when alt => p.Back,
            Key.Right when alt => p.Forward,
            Key.Up when alt => p.Up,
            Key.BrowserBack => p.Back,
            Key.BrowserForward => p.Forward,
            Key.F6 when none && _tab.Right is not null => () => { Activate(Other(p)!); _tab.Active.FocusList(); },
            _ => null
        };
        // and these not while somebody is typing
        if (act is null && Keyboard.FocusedElement is not TextBox)
            act = key switch
            {
                Key.Enter when none => p.OpenSelected,
                Key.Enter when ctrl => () => { foreach (var x in p.Selected.Where(x => x.Folder)) NewTab(x.Path, show: false); },
                Key.Enter when alt => () => { if (p.Selected is { Count: > 0 } all) Run.Properties(new WindowInteropHelper(this).Handle, [.. all.Select(x => x.Path)]); },
                Key.Back when none => p.Back,
                Key.Delete when none => () => p.Delete(false),
                Key.Delete when m == ModifierKeys.Shift => () => p.Delete(true),
                Key.F2 when none => p.Rename,
                Key.C when ctrl => () => p.Copy(false),
                Key.X when ctrl => () => p.Copy(true),
                Key.V when ctrl => () => p.Paste(),
                Key.C when both => p.CopyPaths,
                Key.Z when ctrl => Undo,
                Key.Y when ctrl => Redo,
                Key.Z when both => Redo,
                Key.A when ctrl => p.SelectAll,
                Key.I when both => p.Invert,
                Key.S when both => () => ToShelf(p.Selected.Select(x => x.Path)),
                Key.F8 when none => CompareSides,
                >= Key.D1 and <= Key.D6 when m == (ModifierKeys.Control | ModifierKeys.Alt) => () => p.Colour(1 << (key - Key.D1)),
                Key.F7 when none => () => ToOther(p, false),
                Key.F7 when m == ModifierKeys.Shift => () => ToOther(p, true),
                Key.N when m == (ModifierKeys.Control | ModifierKeys.Alt) => p.GatherThem,
                Key.N when both => () => p.NewThing(true),
                >= Key.D1 and <= Key.D6 when both => () => p.SetView(key - Key.D1),
                Key.Space when none && !p.Typing => () => Look(p),
                Key.Apps when none => () => p.ShowMenuByKey(false),
                Key.F10 when m == ModifierKeys.Shift => () => p.ShowMenuByKey(true),
                Key.Escape when none && p.Searching => p.Back,
                _ => null
            };
        // on the start page the cards have the Enter key
        if (act is null || key == Key.Enter && p.Path == Pane.Home && !p.Searching) return;
        e.Handled = true;
        act();
    }

    // ---------- what is kept ----------

    public void ToggleHidden()
    {
        Store.Update(s => s.ShowHidden = !s.ShowHidden);
        Say(Store.Current.ShowHidden ? "Hidden files are shown" : "Hidden files aren't shown");
        App.RefreshAll();
    }

    public void ToggleSizes()
    {
        Store.Update(s => s.FolderSizes = !s.FolderSizes);
        Say(Store.Current.FolderSizes ? "Folders show how large they are, in the view with details" : "Folders don't show how large they are");
        App.RefreshAll(again: true);
    }

    public void ToggleTicks()
    {
        Store.Update(s => s.TickBoxes = !s.TickBoxes);
        App.RefreshAll(again: true);
    }

    public void CompareSides()
    {
        if (_tab is { Left.HasFolder: true, Right.HasFolder: true }) new SyncWindow(this, _tab.Left.Path, _tab.Right.Path).Show();
        else Say("Show two folders side by side first (Ctrl+E).");
    }

    public void RefreshAll() { foreach (var p in All()) p.Refresh(); }

    /// <summary>Two folders side by side may have pictures of two sizes: they are fetched for the larger.</summary>
    public void PictureSizes()
    {
        if (_tab is null) return;
        var side = Math.Max(_tab.Left.Side, _tab.Right?.Side ?? 0);
        if (side > 0) Pictures.ThumbUnits = side;
    }

    private void SaveWidths() => Store.Update(s =>
    {
        if (!s.SidebarOff) s.SidebarWidth = _sideColumn.ActualWidth;
        if (s.PreviewOpen) s.PreviewWidth = _previewColumn.ActualWidth;
    });

    private void Save()
    {
        var max = WindowState == WindowState.Maximized;
        var b = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        Store.Update(s =>
        {
            s.Maximized = max;
            if (b is { Width: > 0, Height: > 0 }) (s.Width, s.Height) = (b.Width, b.Height);
            s.Tabs = [.. _tabs.Select(t => new SavedTab(t.Left.Path, t.Right?.Path)).Select(t => new SavedTab(Far.Lasting(t.Left) ? t.Left : Far.Phones, t.Right is { } r && !Far.Lasting(r) ? null : t.Right))];
            s.Tab = _tabs.IndexOf(_tab);
        });
    }

    // ---------- the settings ----------

    public void OpenSettings() => SettingsKit.Show(this, null,
        new SettingsSection("Files", G.Folder, FileSettings),
        new SettingsSection("Opening", G.Window, OpenSettingsPage));

    private static UIElement FileSettings()
    {
        var page = SettingsKit.Stack(SettingsKit.Heading("What is shown", first: true));
        void Switch(string title, string note, Func<Settings, bool> get, Action<Settings, bool> set) =>
            page.Children.Add(SettingsKit.Switch(title, note, get(Store.Current), v => { Store.Update(s => set(s, v)); App.RefreshAll(again: true); }));
        Switch("Hidden files", "Also with Ctrl+H.", s => s.ShowHidden, (s, v) => s.ShowHidden = v);
        Switch("Windows' protected files", "Files Windows hides even when hidden files are shown. Leave them alone unless you know what they do.", s => s.ShowSystem, (s, v) => s.ShowSystem = v);
        Switch("Endings of file names", "Shows \"photo.jpg\" and not just \"photo\".", s => s.ShowExtensions, (s, v) => s.ShowExtensions = v);
        Switch("Folders first", "Off: folders are sorted in among the files.", s => s.FoldersFirst, (s, v) => s.FoldersFirst = v);
        Switch("Boxes to tick", "One in front of each file, to select several without the Ctrl key.", s => s.TickBoxes, (s, v) => s.TickBoxes = v);
        Switch("How large folders are", "In the view with details. They are counted while you look at a folder.", s => s.FolderSizes, (s, v) => s.FolderSizes = v);
        page.Children.Add(SettingsKit.Heading("Copying"));
        page.Children.Add(SettingsKit.Card("Check copies", "Reads every copy back from the drive and compares it with the original.",
            Ui.Choices("check", ["USB sticks", "Always", "Never"], (int)Store.Current.CheckCopies, i => Store.Update(s => s.CheckCopies = (Checking)i), "Check copies")));
        page.Children.Add(SettingsKit.Heading("Deleting"));
        page.Children.Add(SettingsKit.Switch("Ask before moving to the Recycle Bin", "Ctrl+Z brings back what you deleted. FileDeck always asks before deleting something for good.", Store.Current.AskBeforeRecycling, v => Store.Update(s => s.AskBeforeRecycling = v)));
        return page;
    }

    private static UIElement OpenSettingsPage()
    {
        var page = SettingsKit.Stack(SettingsKit.Heading("Starting", first: true));
        page.Children.Add(SettingsKit.Switch("Open the last tabs again", "Off: FileDeck begins at Home.", Store.Current.RestoreTabs, v => Store.Update(s => s.RestoreTabs = v)));
        page.Children.Add(SettingsKit.Switch("Folders from other apps in a new window", "Off: they open as a tab in the window you used last.", Store.Current.NewWindow, v => Store.Update(s => s.NewWindow = v)));
        page.Children.Add(SettingsKit.Switch("Open archives like folders", "ZIP, 7z, RAR, ISO and others open in FileDeck. Off: they open in their own program.", Store.Current.OpenArchives, v => Store.Update(s => s.OpenArchives = v)));
        page.Children.Add(SettingsKit.Heading("Folders of other programs"));
        var switched = false;
        CheckBox opener = null!;
        opener = SettingsKit.Switch("Open them in FileDeck and not in File Explorer", "\"Show in folder\" of a browser, folders on the desktop, and File Explorer's button on the taskbar. Turn it off again before you remove FileDeck. A few programs start File Explorer itself; those keep doing that.", FolderOpener.On, v =>
        {
            if (switched) return;
            if (FolderOpener.Set(v)) return;
            switched = true;
            opener.IsChecked = !v;
            switched = false;
            Dialog.Tell(Window.GetWindow(opener), "It couldn't be changed", FolderOpener.Taken ? "Another program opens the folders already. Turn it off there first." : "Windows didn't let FileDeck change it.");
        });
        page.Children.Add(opener);
        page.Children.Add(SettingsKit.Heading("Win+E"));
        page.Children.Add(SettingsKit.Card("Win+E is set in BarDeck", "While BarDeck runs, Win+E opens FileDeck. To get File Explorer back: BarDeck's settings › Shortcuts › \"Files\"."));
        return page;
    }
}
