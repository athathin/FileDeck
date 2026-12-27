using System.IO;
using FileDeck.Files;
using FileDeck.Shell;

namespace FileDeck;

// Looking into archives, colours, and how large the folders are.
internal sealed partial class Pane
{
    public bool InArchive => Arc.Is(Path) && !_failed;

    private void ArchiveMenu(MenuBuilder m, List<Entry> all)
    {
        var (paths, file) = (all.Select(e => e.Path).ToList(), Arc.FileOf(Path));
        var beside = System.IO.Path.GetDirectoryName(file)!;
        if (all.Count > 0)
        {
            m.Add("Open", () => OpenIt(all), all[0].Folder ? G.FolderOpen : G.Open, "Enter");
            if (all is [{ Folder: true } f]) { m.Add("Open in a new tab", () => _window.NewTab(f.Path), G.Add, "Ctrl+Enter"); m.Add("Open beside this one", () => _window.Beside(f.Path), G.Split); }
            m.Add("Quick look", () => new QuickLook(_window, this).Show(), G.Preview, "Space", all.Count == 1);
            m.Line();
            m.Add("Copy", () => Copy(false), G.Copy, "Ctrl+C");
            m.Add($"Take out to \"{Places.NameOf(beside)}\"", () => Transfer(paths, beside, false), G.Download);
            if (_window.Other(this) is { CanTake: true } other) m.Add("Take out to the other side", () => Transfer(paths, other.Path, false), G.Forward, "F7");
            return;
        }
        m.Sub("View", G.View, [.. Views()]);
        m.Sub("Sort by", G.Sort, [.. Sorts()]);
        m.Add("Refresh", () => Refresh(), G.Refresh, "F5");
        m.Line();
        m.Add("Take everything out to its own folder", () => TakeAllOut(file), G.Download);
        if (Run.Deck("PackDeck") is { } pack) m.Add("Open in PackDeck", () => Run.Tell(pack, file), G.Zip);
    }

    /// <summary>Everything in an archive into a new folder beside it, with the archive's name.</summary>
    private void TakeAllOut(string file)
    {
        var (beside, name) = (System.IO.Path.GetDirectoryName(file)!, System.IO.Path.GetFileNameWithoutExtension(file));
        if (name.EndsWith(".tar", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        var to = Fresh.Free(beside, name);
        try { Directory.CreateDirectory(to); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _window.Say("Windows didn't let FileDeck make a folder there."); return; }
        Transfer([file + "|"], to, false, () => _window.NewTab(to));
    }

    /// <summary>A file in an archive is taken out for its program; an archive in an archive is looked into.</summary>
    private async void OpenPacked(Entry e)
    {
        _window.Say($"Taking \"{e.Name}\" out of the archive…");
        try
        {
            if (await Task.Run(() => Arc.Local(e.Path)) is not { } file) return;
            _window.Quiet();
            if (Arc.Can(e)) { Go(file + "|"); return; }
            if (await Run.Open(file) is { } wrong) Dialog.Tell(_window, "It couldn't be opened", wrong);
        }
        catch (Exception x) when (x is IOException or InvalidDataException or UnauthorizedAccessException) { _window.Say(x.Message); }
    }

    // ---------- colours ----------

    public void Colour(int bit)
    {
        if (Far.Is(Path) && !Far.Gathered(Path) || Chosen is not { Count: > 0 } paths) return;
        // all of them have it: it goes; else all of them get it
        Tags.Set(paths, bit, !paths.TrueForAll(p => (Tags.Of(p) & bit) != 0));
    }

    private void TagMenu(MenuBuilder m, List<string> paths)
    {
        var item = m.Sub("Colour", G.Tag);
        foreach (var (i, (name, _)) in Tags.All.Index())
        {
            var bit = 1 << i;
            var on = paths.TrueForAll(p => (Tags.Of(p) & bit) != 0);
            item.Items.Add(Ui.Item(on ? name + "  ✓" : name, () => Colour(bit), keys: "Ctrl+Alt+" + (i + 1), image: Tags.Dots(bit)));
        }
        item.Items.Add(new System.Windows.Controls.Separator());
        item.Items.Add(Ui.Item("No colour", () => Tags.Set(paths, 63, false), G.Close, enabled: paths.Exists(p => Tags.Of(p) != 0)));
    }

    private void OnTags()
    {
        if (Tags.Is(Path) && !Searching) Refresh();
        foreach (var e in _items) e.Tell(nameof(Entry.Dots));
    }

    // ---------- how large the folders are ----------

    private static readonly Dictionary<string, (long Size, long At)> Sizes = new(StringComparer.OrdinalIgnoreCase);
    private int _sizeTurn;

    /// <summary>Counts what is in each folder of the list, one after the other and with few hands, as long as one stays here.</summary>
    private async void MeasureFolders()
    {
        var turn = ++_sizeTurn;
        var stop = _stop.Token;
        if (!Store.Current.FolderSizes || Tiles || Searching || !HasFolder || Places.KindOf(Path) == DriveType.Network) return;
        // a stick that is being written to has no time for this
        if (Job.Now.Exists(j => j.Uses(Path[0]))) return;
        var now = Environment.TickCount64;
        if (Sizes.Count > 5000) Sizes.Clear();
        var todo = new List<Entry>();
        foreach (var e in _items.Where(e => e.Folder && !e.Online && (e.Attributes & FileAttributes.ReparsePoint) == 0))
            if (Sizes.TryGetValue(e.Path, out var s) && now - s.At < 120_000) e.Inside = s.Size; else todo.Add(e);
        ShowShares();
        if (todo.Count == 0) return;
        try
        {
            // most folders are only passed by
            await Task.Delay(400, stop);
            foreach (var e in todo)
            {
                var (bytes, _, _) = await Task.Run(() => Listing.Measure([e.Path], stop, hands: 2), stop);
                if (stop.IsCancellationRequested || turn != _sizeTurn) return;
                Sizes[e.Path] = (bytes, Environment.TickCount64);
                e.Inside = bytes;
                ShowShares();
            }
            // only now the order is known
            if (_look.Sort != SortBy.Size || Searching) return;
            var chosen = Chosen;
            var all = _items.ToList();
            all.Sort(Listing.Order(_look));
            if (all.SequenceEqual(_items)) return;
            _items.Fill(all);
            Select(chosen, scroll: false);
        }
        catch (OperationCanceledException) { }
        catch (Exception x) { Log.Write(x, "Folder sizes"); }
    }

    /// <summary>The bars under the sizes: against the largest one here.</summary>
    private void ShowShares()
    {
        var most = _items.Count == 0 ? 0 : _items.Max(e => e.Weight);
        foreach (var e in _items) e.Share = most > 0 && e.Weight > 0 ? (double)e.Weight / most : 0;
    }
}
