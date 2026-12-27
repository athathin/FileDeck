using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using FileDeck.Files;
using FileDeck.Shell;

namespace FileDeck;

// What is done with files, and the start page.
internal sealed partial class Pane
{
    private static readonly HashSet<string> Packed = [".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".xz", ".bz2", ".zst", ".iso", ".cab"];
    private IntPtr Handle => new WindowInteropHelper(_window).Handle;
    private List<string> Chosen => [.. Selected.Select(e => e.Path)];

    public async void OpenIt(IReadOnlyList<Entry> all)
    {
        // what was deleted can be looked at, but is worked with only after it was put back
        if (all.Any(e => Far.Binned(e.Path))) { if (all.Count == 1) new QuickLook(_window, this).Show(); return; }
        if (all.Count == 1 && all[0].Folder) { Go(all[0].Path); return; }
        if (all.Count > 12 && !Dialog.Confirm(_window, $"Open {all.Count} things at once?", "Each of them opens in a window or a tab of its own.", "Open them")) return;
        foreach (var e in all)
        {
            if (e.Folder) { _window.NewTab(e.Path, show: false); continue; }
            if (Far.Shell(e.Path)) { Fetch(e); continue; }
            if (Arc.Is(e.Path)) { OpenPacked(e); continue; }
            if (Store.Current.OpenArchives && Arc.Can(e)) { if (all.Count == 1) Go(e.Path + "|"); else _window.NewTab(e.Path + "|", show: false); continue; }
            // a shortcut to a folder goes there
            if (e.Extension == ".lnk" && DeckUpdates.Shortcuts.Target(e.Path) is { } to && Directory.Exists(to)) { if (all.Count == 1) Go(to); else _window.NewTab(to, show: false); continue; }
            if (await Run.Open(e.Path) is { } wrong) Dialog.Tell(_window, "It couldn't be opened", wrong);
        }
    }

    public void OpenSelected() { if (Selected is { Count: > 0 } all) OpenIt(all); }

    public void Copy(bool cut)
    {
        if (Selected.Exists(e => Far.Binned(e.Path))) { _window.Say("Restore it first: in the Recycle Bin files have other names."); return; }
        if (Far.Shell(Path) || Arc.Is(Path)) cut = false;
        if (Chosen is { Count: > 0 } paths && !Clips.Set(paths, cut)) _window.Say("Another program is using the clipboard. Try again.");
    }

    public void Paste(string? into = null)
    {
        into ??= CanTake ? Path : null;
        if (into is null) return;
        if (Clips.Get() is not var (paths, cut)) { if (!Far.Is(into)) PasteContent(into); return; }
        if (cut && paths.All(p => Ops.Same(System.IO.Path.GetDirectoryName(p), into))) { Clips.Moved(); return; }
        Transfer(paths, into, cut, cut ? Clips.Moved : null);
    }

    /// <summary>A picture or text that was copied somewhere becomes a file.</summary>
    private async void PasteContent(string into)
    {
        if (Fresh.FromClipboard(into) is not { } work) return;
        var r = await work;
        if (!Ops.Same(into, Path)) Refresh(); else Made(r, into);
    }

    /// <summary>Copies or moves things into a folder.</summary>
    public async void Transfer(IReadOnlyList<string> paths, string to, bool move, Action? then = null)
    {
        // what has gone since can't hold up the others
        var there = paths.Where(p => Far.Shell(p) || Arc.Is(p) || Ops.Exists(p)).ToList();
        if (there.Exists(p => Far.Shell(p) || Arc.Is(p))) move = false;
        if (there.Count == 0) { _window.Say("Those files aren't there any more."); return; }
        // a folder that is there already: mostly the copy was begun before
        var resume = false;
        if (!Ops.Quiet && !Far.Is(to) && there.Exists(p => !Ops.Same(System.IO.Path.GetDirectoryName(p), to) && Directory.Exists(p) && Directory.Exists(System.IO.Path.Combine(to, Places.NameOf(p)))))
        {
            var name = there.Count == 1 ? $"\"{Places.NameOf(there[0])}\" is" : "Some of these folders are";
            var way = Dialog.Choose(_window, $"{name} there already", $"Go on where an earlier copy stopped: files that are there with the same size and date are left as they are, and only the others are {(move ? "moved" : "copied")}. Or let Windows ask about each file.", "Let Windows ask", "Only what is missing");
            if (way < 0) return;
            resume = way == 1;
        }
        var r = await (move ? Ops.Move(Handle, there, to, resume) : Ops.Copy(Handle, there, to, resume: resume));
        if (r.Done) then?.Invoke();
        if (Ops.Same(Path, to)) Refresh(r.There); else Refresh();
        _window.Tell(r, move, to);
    }

    public void Delete(bool forGood) => Delete(Selected, forGood);

    public async void Delete(List<Entry> all, bool forGood)
    {
        if (all.Count == 0) return;
        if (all.Exists(e => Arc.Is(e.Path))) { _window.Say("FileDeck only looks into archives. PackDeck can change them."); return; }
        var what = all.Count == 1 ? $"\"{all[0].Name}\"" : $"these {all.Count:N0} items";
        // by what they are, and not by the page: something dropped on the bin while it is open is only being deleted
        var binned = all.TrueForAll(e => Far.Binned(e.Path));
        if (binned) forGood = true;
        var why = forGood ? null : all.Select(e => Recycle.NoBin(e.Path, e.Size)).FirstOrDefault(w => w is not null);
        if (forGood || why is not null)
        {
            if (!Dialog.Confirm(_window, $"Delete {what} for good?", (why is null ? "" : why + " ") + "This can't be undone.", "Delete for good")) return;
            forGood = true;
        }
        else if (Store.Current.AskBeforeRecycling && !Dialog.Confirm(_window, $"Delete {what}?", "It goes to the Recycle Bin.", "Delete")) return;
        if (binned) { Throw(all); return; }
        // the one after them is next
        var next = _items.SkipWhile(e => e != all[^1]).Skip(1).FirstOrDefault(e => !all.Contains(e));
        var r = await Ops.Delete(Handle, [.. all.Select(e => e.Path)], forGood);
        if (Searching) foreach (var e in all) { if (!Ops.Exists(e.Path)) _items.Remove(e); }
        else Refresh(r.Done ? next?.Path : null);
        ShowStatus();
        if (r.Steps.Count > 0) _window.Say($"{(r.Steps.Count == 1 ? $"\"{Places.NameOf(r.Steps[0].From)}\" is" : $"{Fmt.Items(r.Steps.Count)} are")} in the Recycle Bin", undo: true);
    }

    public async void NewThing(bool folder)
    {
        if (!HasFolder) return;
        var path = Path;
        Made(await Ops.New(Handle, path, folder ? "New folder" : "New text document.txt", folder), path);
    }

    // ---------- renaming ----------

    private (Entry Entry, TextBox Box)? _renaming;

    public void Rename()
    {
        var all = Selected;
        if (all.Count == 0 || Far.Is(Path) && !Far.Gathered(Path)) return;
        if (all.Count > 1) { if (RenameWindow.Ask(_window, all) is { } names) Apply(names); return; }
        var e = all[0];
        _list.ScrollIntoView(e);
        e.Editing = true;
        Dispatcher.BeginInvoke(() =>
        {
            if (_list.ItemContainerGenerator.ContainerFromItem(e) is not ListViewItem row || FindIn<TextBox>(row) is not { } box) { e.Editing = false; return; }
            _renaming = (e, box);
            box.Text = e.Name;
            Ui.AutomationName(box, "New name");
            box.Focus();
            box.Select(0, !e.Folder && e.Name.LastIndexOf('.') is > 0 and var dot ? dot : e.Name.Length);
            box.PreviewKeyDown += (_, k) =>
            {
                if (k.Key is not (Key.Enter or Key.Escape or Key.Tab)) return;
                k.Handled = true;
                EndRename(k.Key != Key.Escape);
                FocusList();
            };
            box.LostKeyboardFocus += (_, f) => { if (f.NewFocus is not (System.Windows.Controls.ContextMenu or MenuItem) && _renaming?.Box == box) EndRename(); };
        }, DispatcherPriority.Loaded);
    }

    private void EndRename(bool keep = true)
    {
        if (_renaming is not var (e, box)) return;
        _renaming = null;
        var name = box.Text.Trim();
        e.Editing = false;
        if (!keep || name == e.Name || name.Length == 0) return;
        if (Renames.Problem(name) is { } wrong) { _window.Say(wrong); return; }
        Apply([(e.Path, name)]);
    }

    private async void Apply(IReadOnlyList<(string Path, string Name)> names)
    {
        var r = await Ops.Rename(Handle, names);
        if (Searching)
        {
            foreach (var s in r.Steps)
                if (_items.FirstOrDefault(x => x.Path == s.From) is { } old && Entry.At(s.To) is { } now) _items[_items.IndexOf(old)] = now;
        }
        else Refresh(r.There);
        if (names.Count > 1 && r.Steps.Count > 0) _window.Say($"Renamed {Fmt.Items(names.Count)}", undo: true);
    }

    // ---------- the start page ----------

    private int _homeTurn;

    public async void ShowHome()
    {
        _home.Visibility = Visibility.Visible;
        (_status.Text, _free.Text) = ("", "");
        var turn = ++_homeTurn;
        var disks = await Task.Run(Places.Disks);
        var recent = await Task.Run(() => Store.Current.Recent.ToArray().Where(Directory.Exists).Take(8).ToList());
        if (turn != _homeTurn || Path != Home) return;
        var page = new StackPanel { Margin = new Thickness(18, 10, 18, 18) };
        page.Children.Add(Ui.Heading("Drives"));
        var row = new WrapPanel { Margin = new Thickness(0, 10, 0, 18) };
        foreach (var d in disks) row.Children.Add(DiskCard(d));
        page.Children.Add(row);
        if (recent.Count > 0)
        {
            page.Children.Add(Ui.Heading("Folders you were in"));
            var list = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            foreach (var r in recent) list.Children.Add(FolderCard(r));
            page.Children.Add(list);
        }
        _home.Content = page;
    }

    private Button HomeCard(string path, string name, UIElement inside, double width)
    {
        var b = new Button { Content = inside, Width = width, Margin = new Thickness(0, 0, 10, 10), Padding = new Thickness(14, 12, 14, 12), HorizontalContentAlignment = HorizontalAlignment.Stretch, ToolTip = path };
        Ui.AutomationName(b, name);
        b.Click += (_, _) => Go(path);
        b.PreviewMouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) _window.NewTab(path, show: false); };
        HookDrop(b, () => path);
        return b;
    }

    private Button DiskCard(Places.Disk d)
    {
        var used = d.Total > 0 ? 1 - (double)d.Free / d.Total : 0;
        var bar = new ProgressBar { Maximum = 1, Value = used, Height = 6, Margin = new Thickness(0, 10, 0, 6) };
        if (used > 0.9) bar.Foreground = Ui.R("Danger");
        var inside = new StackPanel { Width = 208 };
        inside.Children.Add(Ui.IconText(Places.Glyph(d.Path), d.Name));
        inside.Children.Add(bar);
        inside.Children.Add(Ui.Muted(d.Total == 0 ? "Not connected" : $"{Fmt.Size(d.Free)} free of {Fmt.Size(d.Total)}", 12));
        var b = HomeCard(d.Path, d.Name, inside, 240);
        var m = new ContextMenu();
        m.Items.Add(Ui.Item("Open in a new tab", () => _window.NewTab(d.Path), G.Add));
        if (Run.Deck("DiskDeck") is { } disk) m.Items.Add(Ui.Item("What takes the space", () => Run.Tell(disk, d.Path), G.Pie));
        foreach (var i in _window.DriveItems(d)) m.Items.Add(i);
        m.Items.Add(Ui.Item("Find duplicates", () => new DupesWindow(_window, d.Path).Show(), G.Twins));
        m.Items.Add(Ui.Item("Properties", () => Run.Properties(Handle, [d.Path]), G.Info));
        b.ContextMenu = m;
        return b;
    }

    private Button FolderCard(string path)
    {
        var inside = new StackPanel { Width = 208 };
        var name = Ui.IconText(Places.Glyph(path), Places.NameOf(path));
        var under = Ui.Muted(Places.Parent(path) ?? "", 11.5, new Thickness(0, 3, 0, 0));
        (under.TextWrapping, under.TextTrimming) = (TextWrapping.NoWrap, TextTrimming.CharacterEllipsis);
        inside.Children.Add(name);
        inside.Children.Add(under);
        return HomeCard(path, Places.NameOf(path), inside, 240);
    }
}
