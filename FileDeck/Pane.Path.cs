using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FileDeck.Files;
using FileDeck.Shell;

namespace FileDeck;

// The way to the folder, on top: every step can be gone to and dropped on, and the arrows between them show what lies beside.
internal sealed partial class Pane
{
    private ScrollViewer _way = null!;

    /// <summary>The bar itself stands for the folder that is open; near its ends a long way moves along under the mouse.</summary>
    private Border WayBar()
    {
        _way = new ScrollViewer { Content = _crumbs, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        _crumbs.SizeChanged += (_, _) => _way.ScrollToRightEnd();
        var place = new Border { CornerRadius = new CornerRadius(8), Child = _way, Padding = new Thickness(4, 0, 4, 0), Height = 32, Cursor = Cursors.IBeam, ToolTip = "Click beside the names to type an address (Ctrl+L)" };
        place.SetResourceReference(BackgroundProperty, "Card");
        place.MouseLeftButtonDown += (_, _) => EditAddress();
        HookDrop(place, () => CanTake ? Path : null, spring: false);
        place.PreviewDragOver += (_, e) =>
        {
            var x = e.GetPosition(place).X;
            if (x < 26) _way.ScrollToHorizontalOffset(_way.HorizontalOffset - 14); else if (x > place.ActualWidth - 26) _way.ScrollToHorizontalOffset(_way.HorizontalOffset + 14);
        };
        return place;
    }

    private void ShowWhere()
    {
        _crumbs.Children.Clear();
        Button Part(object content, string name, double side)
        {
            var b = new Button { Content = content, Padding = new Thickness(side, 3, side, 3), Background = Brushes.Transparent, Focusable = false, Cursor = Cursors.Hand };
            Ui.AutomationName(b, name);
            _crumbs.Children.Add(b);
            return b;
        }
        void Crumb(string text, string path, string? glyph = null)
        {
            var b = Part(glyph is null ? new TextBlock { Text = text, FontSize = 13 } : Ui.IconText(glyph, text, size: 13), "Go to " + text, 7);
            b.Click += (_, _) => Go(path);
            b.PreviewMouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) _window.NewTab(path); };
            HookDrop(b, () => path, this);
            if (Far.Is(path) && !Arc.Is(path)) return;
            var arrow = Part(Ui.Glyph(G.Right, 9), "What is in " + text, 4);
            arrow.Click += async (_, _) => Open(await BesideMenu(path), arrow);
            // files held over an arrow open the list of folders behind it, to be dropped into one or to go on from there
            arrow.AllowDrop = true;
            arrow.DragOver += (_, e) => { e.Handled = true; e.Effects = DragDropEffects.None; _dropListAt = Environment.TickCount64; if (_dropListOf != path) ShowDropList(path, arrow); };
        }
        Crumb("Home", Home, G.Home);
        foreach (var (name, path) in Places.Steps(Path)) Crumb(name, path);
        _back.IsEnabled = _past.Count > 0;
        _forward.IsEnabled = _future.Count > 0;
        _up.IsEnabled = Path != Home;
    }

    /// <summary>The folders in a folder; the drives for Home.</summary>
    private static Task<List<(string Name, string Path)>> FoldersIn(string path) => Task.Run(() =>
    {
        try
        {
            if (path == Home) return [.. Places.Disks().Select(d => (d.Name, d.Path))];
            var all = Listing.Read(path, default).Where(e => e.Folder).ToList();
            all.Sort((a, b) => Listing.Natural(a.Name, b.Name));
            return all.ConvertAll(e => (e.Name, e.Path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    });

    private async Task<ContextMenu> BesideMenu(string path)
    {
        var m = new ContextMenu();
        var all = await FoldersIn(path);
        foreach (var (name, at) in all.Take(400))
        {
            var here = Ops.Same(at, Path) || Path.StartsWith(at.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
            m.Items.Add(Ui.Item(name, () => Go(at), here ? G.Check : Places.Glyph(at)));
        }
        if (all.Count == 0) m.Items.Add(Ui.Item("No folders in here", () => { }, enabled: false));
        return m;
    }

    // ---------- the list that opens while files are dragged ----------

    private Popup? _dropList;
    private string? _dropListOf;
    private long _dropListAt;
    private DispatcherTimer? _dropListEnd;

    private async void ShowDropList(string path, UIElement at)
    {
        CloseDropList();
        _dropListOf = path;
        await Task.Delay(350);
        // (only passed by)
        if (_dropListOf != path || Environment.TickCount64 - _dropListAt > 300) { if (_dropListOf == path) _dropListOf = null; return; }
        var all = await FoldersIn(path);
        if (_dropListOf != path) return;
        var rows = new StackPanel { MinWidth = 180 };
        foreach (var (name, to) in all.Take(400))
        {
            var b = new Button { Content = Ui.IconText(Places.Glyph(to), name, size: 13), HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 5, 14, 5), Background = Brushes.Transparent, Focusable = false };
            Ui.AutomationName(b, name);
            HookDrop(b, () => to, this);
            b.Click += (_, _) => { CloseDropList(); Go(to); };
            rows.Children.Add(b);
        }
        if (all.Count == 0) rows.Children.Add(Ui.Muted("No folders in here", 12.5, new Thickness(10, 6, 10, 6)));
        var box = Ui.CardBorder(new ScrollViewer { Content = rows, MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false }, new Thickness(5));
        box.AllowDrop = true;
        box.PreviewDragOver += (_, _) => _dropListAt = Environment.TickCount64;
        box.DragOver += (_, e) => { if (e.Handled) return; e.Handled = true; e.Effects = DragDropEffects.None; };
        _dropList = new Popup { Child = box, PlacementTarget = at, Placement = PlacementMode.Bottom, StaysOpen = true, AllowsTransparency = true, IsOpen = true };
        _dropListAt = Environment.TickCount64;
        // Windows goes on telling where the files are, also when they are held still: silence means they are elsewhere
        _dropListEnd ??= new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Input, (_, _) => { if (Environment.TickCount64 - _dropListAt > 900) CloseDropList(); }, Dispatcher);
        _dropListEnd.Start();
    }

    private void CloseDropList()
    {
        _dropListEnd?.Stop();
        _dropListOf = null;
        if (_dropList is null) return;
        _dropList.IsOpen = false;
        _dropList = null;
    }
}
