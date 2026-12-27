using System.IO;
using System.Windows;
using System.Windows.Controls;
using FileDeck.Files;
using FileDeck.Shell;

namespace FileDeck;

// The pages of the Recycle Bin, of phones and of the network.
internal sealed partial class Pane
{
    private readonly WrapPanel _farBar = new() { Margin = new Thickness(8, 0, 8, 6), Visibility = Visibility.Collapsed };

    /// <summary>Somewhere on a phone, where files can be put.</summary>
    private bool OnPhone => Far.Shell(Path) && !Searching && !_failed;

    private void ShowFarBar()
    {
        _farBar.Children.Clear();
        _farBar.Visibility = Path is Far.Bin or Far.Network && !_failed ? Visibility.Visible : Visibility.Collapsed;
        if (_farBar.Visibility != Visibility.Visible) return;
        void Add(string label, string glyph, Action act) { var b = Ui.Button(glyph, label, act); b.Margin = new Thickness(0, 0, 6, 0); b.Focusable = false; _farBar.Children.Add(b); }
        if (Path == Far.Network) { Add("Give a network folder a drive letter", G.Plug, () => _window.ConnectDrive()); return; }
        Add("Empty the Recycle Bin", G.Delete, EmptyBin);
        Add("Restore everything", G.Undo, () => Restore([.. _items]));
    }

    /// <summary>What stands there when such a place is empty.</summary>
    private (string Title, string Text) NothingHere() => Path switch
    {
        Far.Bin => ("The Recycle Bin is empty", ""),
        Far.Phones => ("No phone is connected", "Connect it with a cable, unlock it, and choose \"File transfer\" on it. Then press F5."),
        Far.Network => ("No other computers were found", "You can also type an address: \\\\name-of-the-computer (Ctrl+L)."),
        Library.All => ("There are no libraries", "Windows keeps them where File Explorer can make them."),
        _ => ("Nothing here", Far.Is(Path) || Store.Current.ShowHidden ? "" : "Hidden files aren't shown (Ctrl+H).")
    };

    private void BinMenu(MenuBuilder m, List<Entry> all)
    {
        if (all.Count > 0)
        {
            m.Add("Restore", () => Restore(all), G.Undo);
            m.Add("Quick look", () => new QuickLook(_window, this).Show(), G.Preview, "Space", all.Count == 1);
            m.Add("Delete for good", () => Delete(true), G.Delete, "Del");
            return;
        }
        m.Sub("View", G.View, [.. Views()]);
        m.Sub("Sort by", G.Sort, [.. Sorts()]);
        m.Add("Refresh", () => Refresh(), G.Refresh, "F5");
        m.Line();
        m.Add("Empty the Recycle Bin", EmptyBin, G.Delete, enabled: _items.Count > 0 && !Searching);
        m.Add("Restore everything", () => Restore([.. _items]), G.Undo, enabled: _items.Count > 0 && !Searching);
    }

    private void PhoneMenu(MenuBuilder m, List<Entry> all)
    {
        var paths = all.Select(e => e.Path).ToList();
        if (all.Count > 0)
        {
            m.Add("Open", () => OpenIt(all), all[0].Folder ? G.FolderOpen : G.Open, "Enter");
            if (all is [{ Folder: true } f]) { m.Add("Open in a new tab", () => _window.NewTab(f.Path), G.Add, "Ctrl+Enter"); m.Add("Open beside this one", () => _window.Beside(f.Path), G.Split); if (IsShare(f.Path)) m.Add("Give it a drive letter", () => _window.ConnectDrive(f.Path), G.Plug); if (Library.Is(f.Path)) m.Add("Which folders are in it", () => Run.Properties(Handle, [Library.FileOf(f.Path)]), G.Info); }
            m.Line();
        }
        if (all.Count > 0 && !paths.TrueForAll(p => Far.Parent(p) is Far.Phones or Far.Network or Library.All))
        {
            m.Add("Copy", () => Copy(false), G.Copy, "Ctrl+C");
            if (_window.Other(this) is { CanTake: true } other) m.Add("Copy to the other side", () => Transfer(paths, other.Path, false), G.Forward, "F7");
            if (OnPhone) m.Add("Delete for good", () => Delete(true), G.Delete, "Del");
        }
        if (all.Count > 0) return;
        m.Sub("View", G.View, [.. Views()]);
        m.Sub("Sort by", G.Sort, [.. Sorts()]);
        m.Add("Refresh", () => Refresh(), G.Refresh, "F5");
        if (OnPhone) { m.Line(); m.Add("Paste", () => Paste(), G.Paste, "Ctrl+V", Clips.HasFiles); }
    }

    /// <summary>"\\\\computer\\folder": what can have a letter.</summary>
    private static bool IsShare(string path) => path.StartsWith(@"\\") && path.TrimEnd('\\').Count(c => c == '\\') == 3;

    /// <summary>Files can be put here.</summary>
    public bool CanTake => HasFolder || OnPhone;

    // ---------- the bin ----------

    private async void Restore(List<Entry> all)
    {
        if (all.Count == 0) return;
        var r = await Ops.Restore([.. all.Select(e => (e.Path, System.IO.Path.Combine(e.Where, e.Name)))]);
        Refresh();
        _window.Say(r.Done ? $"{(all.Count == 1 ? $"\"{all[0].Name}\" is" : $"{Fmt.Items(r.Steps.Count)} are")} back where {(all.Count == 1 ? "it was" : "they were")}" : $"{all.Count - r.Steps.Count} of {Fmt.Items(all.Count)} couldn't be put back.");
    }

    private void EmptyBin()
    {
        var all = _items.ToList();
        if (all.Count == 0) { _window.Say("The Recycle Bin is empty."); return; }
        if (Dialog.Confirm(_window, "Empty the Recycle Bin?", $"{Fmt.Items(all.Count)}, {Fmt.Size(all.Sum(e => e.Size))}. This can't be undone.", "Delete for good")) Throw(all);
    }

    private async void Throw(List<Entry> all)
    {
        await Ops.Delete(Handle, [.. all.Select(e => e.Path)], true);
        // the notes of those that are gone; one that couldn't be deleted keeps its own
        await Task.Run(() => { foreach (var e in all) if (!Ops.Exists(e.Path)) try { File.Delete(Far.NoteOf(e.Path)); } catch { } });
        Fast.BinChanged();
        Refresh();
    }

    // ---------- phones ----------

    /// <summary>A file on a phone is fetched first: programs can't open it there.</summary>
    private async void Fetch(Entry e)
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "FileDeck", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        var r = await Ops.Copy(Handle, [e.Path], folder, remember: false);
        if (r.Done && Directory.GetFiles(folder) is [var file, ..]) { if (await Run.Open(file) is { } wrong) Dialog.Tell(_window, "It couldn't be opened", wrong); }
        else _window.Say($"\"{e.Name}\" couldn't be fetched.");
    }
}
