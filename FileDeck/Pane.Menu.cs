using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using FileDeck.Files;
using FileDeck.Shell;

namespace FileDeck;

// The right-click menu: laid out like File Explorer's, with what FileDeck adds, and with the lines of other programs.
internal sealed partial class Pane
{
    private static void Open(ContextMenu m, UIElement? at)
    {
        m.PlacementTarget = at;
        // a list is large: from the keyboard its menu opens near its top
        m.Placement = at is null ? PlacementMode.MousePoint : at is ListView ? PlacementMode.Relative : PlacementMode.Bottom;
        if (at is ListView) (m.HorizontalOffset, m.VerticalOffset) = (30, 50);
        m.IsOpen = true;
    }

    /// <summary>From the keyboard it opens at the selected thing.</summary>
    public void ShowMenuByKey(bool windows)
    {
        if (Path == Home && !Searching) return;
        ShowMenu(windows, _list.SelectedItem is { } x && _list.ItemContainerGenerator.ContainerFromItem(x) is ListViewItem c ? c : _list);
    }

    private int _menuTurn;

    private async void ShowMenu(bool windows, UIElement? at)
    {
        if (_failed) return;
        var all = Selected;
        if (Far.Is(Path) && !Far.Gathered(Path) && (!Searching || Path == Far.Bin || Arc.Is(Path)))
        {
            var far = new MenuBuilder();
            if (Path == Far.Bin) BinMenu(far, all); else if (Arc.Is(Path)) ArchiveMenu(far, all); else PhoneMenu(far, all);
            Open(far.Menu, at);
            return;
        }
        if (windows) { WindowsMenu(at); return; }
        if (all.Count == 0 && !HasFolder) return;
        var turn = ++_menuTurn;
        var (paths, m) = (all.Select(e => e.Path).ToList(), new MenuBuilder());
        // (a drive that sleeps, or thousands of things: its own lines are enough)
        var asked = paths.Count > 500 ? Task.FromResult<OtherMenu?>(null) : OtherMenu.Ask(Handle, paths, all.Count > 0 ? all[0].Where : Path);
        GetCursorPos(out var p);
        m.Run = (menu, item) => menu.Run(item, Handle, p.X, p.Y);
        if (all.Count > 0) FileMenu(m, all, paths); else FolderMenu(m);
        // mostly the others have answered by then, and the menu opens whole; what comes later is added at its end
        await Task.WhenAny(asked, Task.Delay(130));
        if (turn != _menuTurn) { Close(await asked); return; }
        var ready = asked.IsCompleted;
        if (ready) m.Others(await asked);
        var closed = false;
        m.Menu.Closed += async (_, _) => { closed = true; var o = await asked; _ = Dispatcher.BeginInvoke(() => Close(o), System.Windows.Threading.DispatcherPriority.Background); };
        Open(m.Menu, at);
        if (!ready && await asked is { } late && !closed) m.Others(late);
        static void Close(OtherMenu? o) => o?.Close();
    }

    private void WindowsMenu(UIElement? at)
    {
        var all = Chosen;
        if (all.Count == 0 && !HasFolder) return;
        // Windows builds the menu of several things only for one folder
        var folder = all.Count > 0 ? System.IO.Path.GetDirectoryName(all[0]) ?? Path : Path;
        GetCursorPos(out var p);
        if (at is FrameworkElement e) { var s = e.PointToScreen(new Point(30, Math.Min(e.ActualHeight, 30))); p = new() { X = (int)s.X, Y = (int)s.Y }; }
        switch (NativeMenu.Show((HwndSource)PresentationSource.FromVisual(this), all, folder, p.X, p.Y))
        {
            case "rename": Rename(); break;
            case "delete": Delete(false); break;
            case "cut": Copy(true); break;
            case "copy": Copy(false); break;
            case "paste": Paste(all.Count == 1 && Selected[0].Folder ? all[0] : null); break;
        }
    }

    private void FileMenu(MenuBuilder m, List<Entry> all, List<string> paths)
    {
        var one = all.Count == 1 ? all[0] : null;
        m.Row((G.Cut, "Cut (Ctrl+X)", () => Copy(true), true), (G.Copy, "Copy (Ctrl+C)", () => Copy(false), true),
            (G.Paste, "Paste into this folder", () => Paste(one!.Path), one is { Folder: true } && Clips.HasFiles),
            (G.Rename, "Rename (F2)", Rename, true), (G.Delete, "Delete (Del)", () => Delete(false), true));
        m.Line();
        m.Add("Open", () => OpenIt(all), one is { Folder: true } ? G.FolderOpen : G.Open, "Enter");
        if (one is { Folder: true })
        {
            m.Add("Open in a new tab", () => _window.NewTab(one.Path), G.Add, "Ctrl+Enter");
            m.Add("Open in a new window", () => App.NewWindow(one.Path), G.Window);
            m.Add("Open beside this one", () => _window.Beside(one.Path), G.Split);
        }
        else if (one is not null)
        {
            m.OpenWith = m.Sub("Open with", G.Window, Ui.Item("Choose another app…", () => Run.OpenWith(one.Path), G.More));
            if (one.Extension is ".exe" or ".bat" or ".cmd" or ".msc" or ".msi") m.Add("Run as administrator", async () => { if (await Run.Open(one.Path, "runas") is { } w) Dialog.Tell(_window, "It couldn't be opened", w); }, G.Shield);
        }
        if (one is not null && Arc.Can(one)) { m.Add("Look inside", () => Go(one.Path + "|"), G.FolderOpen); if (Run.Deck("PackDeck") is null) m.Add("Extract to its own folder", () => TakeAllOut(one.Path), G.Zip); }
        if ((Searching || Far.Gathered(Path)) && one is not null) m.Add("Open its folder", () => Go(one.Where, one.Path), G.Folder);
        if (one is { Folder: true })
        {
            var pinned = Store.Current.Pins?.Any(p => Ops.Same(p, one.Path)) == true;
            m.Add(pinned ? "Unpin from the side" : "Pin to the side", () => _window.Pin(one.Path, !pinned), pinned ? G.Unpin : G.Pin);
        }
        if (one is not null && Facts.Editable(one)) m.Add("Edit details", () => EditDetails(one), G.Edit);
        TagMenu(m, paths);
        m.Line();
        DeckItems(all, paths, (label, click, glyph) => m.Add(label, click, glyph));
        m.Line();
        m.Add("Copy as path", () => CopyPaths(), G.Text, "Ctrl+Shift+C");
        if (_window.Other(this) is { HasFolder: true } other)
        {
            m.Add("Copy to the other side", () => Transfer(paths, other.Path, false), G.Forward, "F7");
            m.Add("Move to the other side", () => Transfer(paths, other.Path, true), G.Forward, "Shift+F7");
        }
        m.Add("Put on the shelf", () => _window.ToShelf(paths), G.Add, "Ctrl+Shift+S");
        if (HasFolder)
        {
            m.Add("Move to a new folder", GatherThem, G.NewFolder, "Ctrl+Alt+N");
            m.Add("Create shortcut", () => MakeShortcuts(paths, Path), G.Link);
        }
        m.Line();
        m.Add("Properties", () => Run.Properties(Handle, paths), G.Info, "Alt+Enter");
        m.Add("Show more options", () => WindowsMenu(null), G.More, "Shift+F10");
    }

    /// <summary>What the other Deck apps on this PC can do with them.</summary>
    private void DeckItems(List<Entry> all, List<string> paths, Action<string, Action, string> add)
    {
        void Ask(string label, string app, string glyph, params IEnumerable<string> args)
        {
            if (Run.Deck(app) is not { } exe) return;
            var list = args.ToList();
            add(label, () => { if (!Run.Tell(exe, list)) _window.Say($"{app} didn't start."); }, glyph);
        }
        // a command line has an end
        if (paths.Sum(p => p.Length + 3) > 30_000) return;
        if (all.All(e => Packed.Contains(e.Extension)))
        {
            Ask("Extract here", "PackDeck", G.Zip, ["--extract-here", .. paths]);
            Ask("Extract to its own folder", "PackDeck", G.Zip, ["--extract-folder", .. paths]);
        }
        else Ask("Compress to a ZIP file", "PackDeck", G.Zip, ["--add-zip", .. paths]);
        if (all.All(e => !e.Folder)) Ask("Send to the phone", "SyncDeck", G.Phone, ["--send", .. paths]);
        if (all is [{ Folder: true } f]) Ask("What takes the space", "DiskDeck", G.Pie, f.Path);
    }

    private void FolderMenu(MenuBuilder m)
    {
        var path = Path;
        m.Sub("View", G.View, [.. Views()]);
        m.Sub("Sort by", G.Sort, [.. Sorts()]);
        m.Sub("Group by", G.Group, [.. Groups()]);
        m.Sub("Columns", G.Columns, [.. Columns()]);
        m.Add("Refresh", () => Refresh(), G.Refresh, "F5");
        m.Line();
        m.Add("Paste", () => Paste(), G.Paste, "Ctrl+V", Clips.HasFiles || Fresh.OnClipboard is not null);
        if (Clips.HasFiles) m.Add("Paste as shortcut", PasteShortcut, G.Link);
        if (Ops.NextUndo is { } last) m.Add("Undo: " + last, _window.Undo, G.Undo, "Ctrl+Z");
        if (Ops.NextRedo is { } next) m.Add("Redo: " + next, _window.Redo, G.Redo, "Ctrl+Y");
        m.Line();
        m.New = m.Sub("New", G.Add, Ui.Item("Folder", () => NewThing(true), G.NewFolder, "Ctrl+Shift+N"), Ui.Item("Shortcut", () => Fresh.ShortcutWizard(path), G.Link), new Separator(), Ui.Item("Text document", () => NewThing(false), G.Text));
        m.MakeNew = NewFile;
        m.Line();
        m.Add("Open a terminal here", () => Run.Terminal(path), G.Terminal);
        if (Run.Deck("DiskDeck") is { } disk) m.Add("What takes the space", () => Run.Tell(disk, path), G.Pie);
        if (IsShare(path)) m.Add("Give it a drive letter", () => _window.ConnectDrive(path), G.Plug);
        m.Add("Find duplicates in here", () => new DupesWindow(_window, path).Show(), G.Twins);
        if (_window.Other(this) is { HasFolder: true }) m.Add("Compare with the other side", _window.CompareSides, G.Sync, "F8");
        var pinned = Store.Current.Pins?.Any(p => Ops.Same(p, path)) == true;
        m.Add(pinned ? "Unpin from the side" : "Pin to the side", () => _window.Pin(path, !pinned), pinned ? G.Unpin : G.Pin);
        m.Add("Copy this folder's path", () => Clips.Text(path), G.Text);
        m.Add("Open in File Explorer", () => Run.Explorer(path), G.Window);
        m.Line();
        m.Add("Properties", () => Run.Properties(Handle, [path]), G.Info);
        m.Add("Show more options", () => WindowsMenu(null), G.More, "Shift+F10");
    }

    /// <summary>After dragging with the right button.</summary>
    private void AskDrop(List<string> paths, string to)
    {
        var m = new MenuBuilder();
        m.Add("Copy here", () => Transfer(paths, to, false), G.Copy);
        if (!paths.All(p => Ops.Same(System.IO.Path.GetDirectoryName(p), to))) m.Add("Move here", () => Transfer(paths, to, true), G.Forward);
        m.Add("Create shortcuts here", () => MakeShortcuts(paths, to), G.Link);
        m.Line();
        m.Add("Cancel", () => { }, G.Close);
        Open(m.Menu, null);
    }

    // ---------- the commands behind it ----------

    /// <summary>A song's artist, a photo's title: written into the file itself, as File Explorer does.</summary>
    public async void EditDetails(Entry e)
    {
        var now = await Facts.Details(e);
        if (now.Count == 0) { _window.Say($"\"{e.Name}\" can't hold any details."); return; }
        var page = new StackPanel();
        var boxes = new List<(string Property, string Before, TextBox Box)>();
        foreach (var (property, label, value) in now)
        {
            var box = new TextBox { Text = value, MaxLength = 1000 };
            Ui.AutomationName(box, label);
            page.Children.Add(Ui.Label(label, boxes.Count == 0 ? 0 : 10));
            page.Children.Add(box);
            boxes.Add((property, value, box));
        }
        if (!Dialog.Form(_window, "Details of the file", $"{e.Name}\nSeveral names or tags are parted by a semicolon.", page, "Save")) return;
        var changes = boxes.Where(b => b.Box.Text.Trim() != b.Before).Select(b => (b.Property, b.Box.Text)).ToList();
        if (changes.Count == 0) return;
        // (a file that is shown on the right may be held by its program)
        _window.HidePreview();
        if (await Facts.Change(e.Path, changes) is { } wrong) Dialog.Tell(_window, "The details weren't saved", wrong);
        else _window.Say("The details are saved");
        if (!Searching) Refresh();
        _window.PreviewAgain();
    }

    public void CopyPaths() => Clips.Text(Selected is { Count: > 0 } all ? string.Join(Environment.NewLine, all.Select(x => x.Path)) : Path);

    private async void NewFile(string label, string extension)
    {
        if (!HasFolder || Fresh.Template(extension) is not { } bytes) return;
        var path = Path;
        Made(await Ops.Make("New " + label, () => One()), path);
        IEnumerable<string> One() { var to = Fresh.Free(path, "New " + string.Concat(label.Split(System.IO.Path.GetInvalidFileNameChars())) + extension); File.WriteAllBytes(to, bytes); yield return to; }
    }

    private async void MakeShortcuts(IReadOnlyList<string> to, string folder)
    {
        var r = await Fresh.Shortcuts(to, folder);
        if (Ops.Same(folder, Path)) Refresh(r.There);
        if (!r.Done) _window.Say("The shortcut couldn't be made here."); else if (!Ops.Same(folder, Path)) _window.Say($"Shortcut made in {Places.NameOf(folder)}", undo: true);
    }

    public void PasteShortcut() { if (HasFolder && Clips.Get() is var (paths, _)) MakeShortcuts(paths, Path); }

    /// <summary>All that is selected goes into a new folder, whose name is typed next.</summary>
    public async void GatherThem()
    {
        if (!HasFolder || Chosen is not { Count: > 0 } paths) return;
        var path = Path;
        Made(await Ops.Gather(Handle, paths, Fresh.Free(path, "New folder")), path);
    }

    /// <summary>Something new is there: it's shown, and its name is typed next.</summary>
    private void Made(Outcome r, string path)
    {
        if (r.Steps.Count == 0) { _window.Say("Windows didn't let FileDeck make it here."); return; }
        if (path != Path) return;
        foreach (var s in r.Steps.Where(s => s.Did == Did.Moved)) if (_items.FirstOrDefault(e => e.Path == s.From) is { } gone) _items.Remove(gone);
        if (Entry.At(r.Steps[0].To) is { } e2 && _items.All(x => x.Path != e2.Path)) _items.Insert(Listing.PlaceOf(_items, e2, Listing.Order(_look)), e2);
        _message.Children.Clear();
        Select([r.Steps[0].To]);
        ShowStatus();
        Rename();
    }

    public void SelectAll() { _banding = true; _list.SelectAll(); _banding = false; SelectionDone(); }

    public void Invert()
    {
        var on = Selected.ToHashSet();
        Select([.. _items.Where(e => !on.Contains(e)).Select(e => e.Path)], scroll: false);
        if (on.Count == _items.Count) _list.UnselectAll();
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct ScreenPoint { public int X, Y; }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out ScreenPoint p);
}

/// <summary>Puts a menu together: FileDeck's own lines first, then those of other programs.</summary>
internal sealed class MenuBuilder
{
    // what FileDeck has a line of its own for, by the name Windows gives it in every language
    private static readonly HashSet<string> Own = ["open", "opennewwindow", "opennewtab", "opennewprocess", "openas", "runas", "cut", "copy", "paste", "pastelink", "link", "delete", "rename", "properties", "copyaspath",
        "pintohome", "unpinfromhome", "pintohomefile", "diskdeck", "syncdeck.send", "undo", "redo", "refresh", "{9f156763-7844-4dc4-b2b1-901f640f5155}", "explore", "find", "extract", "powershell", "cmd"];

    public readonly ContextMenu Menu = new();
    public MenuItem? OpenWith, New;
    public Action<string, string>? MakeNew;
    public Action<OtherMenu, OtherItem>? Run;

    public void Add(string label, Action click, string? glyph = null, string? keys = null, bool enabled = true) => Menu.Items.Add(Ui.Item(label, click, glyph, keys, enabled));
    public void Line() { if (Menu.Items.Count > 0 && Menu.Items[^1] is not Separator) Menu.Items.Add(new Separator()); }

    public MenuItem Sub(string label, string glyph, params Control[] inside)
    {
        var item = Ui.Item(label, () => { }, glyph);
        foreach (var i in inside) item.Items.Add(i);
        Menu.Items.Add(item);
        return item;
    }

    /// <summary>The most used ones as a row of symbols, as in Windows 11.</summary>
    public void Row(params (string Glyph, string Name, Action Click, bool Shown)[] all)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (glyph, name, click, shown) in all)
        {
            if (!shown) continue;
            var b = Ui.IconButton(glyph, name, () => { Menu.IsOpen = false; click(); }, 15);
            (b.Width, b.Margin) = (40, new Thickness(0, 0, 4, 0));
            row.Children.Add(b);
        }
        Menu.Items.Add(new MenuItem { Header = row, StaysOpenOnClick = true, Focusable = false, Style = Ui.S("MenuRow") });
    }

    public void Others(OtherMenu? other)
    {
        if (other is null || Run is null) return;
        if (OpenWith is not null && other.Items.Find(i => i.Verb == "openas")?.Inside is { } apps)
        {
            var at = 0;
            foreach (var a in apps.TakeWhile(a => !a.Line)) if (a.Verb != "openas") OpenWith.Items.Insert(at++, Make(other, a));
            if (at > 0) OpenWith.Items.Insert(at, new Separator());
        }
        if (New is not null && other.Items.Find(i => i.Verb == "new")?.Inside is { } kinds)
        {
            // the text document is there already; what only its program can make is left to Windows' own menu
            foreach (var k in kinds.Where(k => k.Verb.StartsWith('.') && k.Verb != ".txt" && Fresh.Template(k.Verb) is not null)) New.Items.Add(Ui.Item(Plain(k.Text), () => MakeNew!(Plain(k.Text), k.Verb), image: k.Icon));
        }
        var seen = new HashSet<string>();
        var first = true;
        foreach (var i in other.Items)
        {
            if (i.Line || !i.Enabled || Own.Contains(i.Verb) || i.Verb == "new" || i.Inside is { Count: 0 } || !seen.Add(Plain(i.Text))) continue;
            if (first) { Line(); first = false; }
            Menu.Items.Add(Make(other, i));
        }
    }

    private MenuItem Make(OtherMenu other, OtherItem i)
    {
        var item = Ui.Item(Plain(i.Text), () => Run!(other, i), i.Checked ? G.Check : null, enabled: i.Enabled, image: i.Icon);
        foreach (var x in i.Inside ?? []) item.Items.Add(x.Line ? new Separator() : Make(other, x));
        return item;
    }

    /// <summary>Without the letter Windows underlines.</summary>
    internal static string Plain(string text) => text.Replace("&&", "\u0001").Replace("&", "").Replace('\u0001', '&');
}
