using System.IO;
using System.Windows;
using FileDeck.Files;
using FileDeck.Shell;

namespace FileDeck;

/// <summary>Files that are there more than once. Of every group at least one always stays.</summary>
internal sealed class DupesWindow : ToolWindow
{
    private sealed class Row(Dupes.Copy f, Dupes.Group g) : ToolRow { public Dupes.Copy File => f; public Dupes.Group Group => g; }

    private static readonly long[] Least = [1, 1 << 20, 100 << 20];
    private readonly string _root;
    private long _least;
    private int _keep;
    private Dupes.Progress _at = new();
    private List<Dupes.Group> _found = [];
    private Dictionary<Dupes.Group, List<Row>> _rows = [];
    private bool _many;

    public DupesWindow(MainWindow main, string root) : base(main, "Duplicates in " + Places.NameOf(root))
    {
        _root = root;
        // on a whole drive the small ones are endless
        var first = root.TrimEnd('\\').Length <= 2 ? 1 : 0;
        _least = Least[first];
        Above.Children.Add(Ui.Heading("Files that are there more than once"));
        Above.Children.Add(Ui.Muted("Each group below is one file and all its copies, with exactly the same content. Tick the copies you don't need: they are deleted, the others stay. One of each group always stays. A double click shows where a file is.", 13, new Thickness(0, 4, 0, 0)));
        ((System.Windows.Controls.TextBlock)Above.Children[1]).TextWrapping = TextWrapping.Wrap;
        Above.Children.Add(Ui.Label("What to keep", 10));
        Above.Children.Add(_keeps);
        Above.Children.Add(Ui.Label("Look at files of", 4));
        Above.Children.Add(Ui.Choices("least", ["Any size", "1 MB and more", "100 MB and more"], first, i => { _least = Least[i]; Look(); }, "Size"));
        Offer();
    }

    private readonly System.Windows.Controls.StackPanel _keeps = new();
    private List<string> _places = [];

    /// <summary>What can stay: the newest, the oldest, or whatever lies in one of the folders that have the most of them.</summary>
    private void Offer()
    {
        _keeps.Children.Clear();
        _keep = 0;
        _keeps.Children.Add(Ui.Choices("keep", ["I tick them myself", "The newest", "The oldest", .. _places.Select(p => $"What is in \"{Path.GetFileName(p)}\"")], 0, i => { _keep = i; Tick(); }, "Keep"));
    }

    /// <summary>The folders the copies are spread over: the first step where their ways part.</summary>
    internal static List<string> Spread(IEnumerable<string> files)
    {
        var ways = files.Select(f => Path.GetDirectoryName(f)!.Split('\\')).ToList();
        if (ways.Count == 0) return [];
        var same = 0;
        while (ways.TrueForAll(w => w.Length > same && w[same].Equals(ways[0][same], StringComparison.OrdinalIgnoreCase))) same++;
        return [.. ways.Where(w => w.Length > same).GroupBy(w => string.Join('\\', w.Take(same + 1)), StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).ThenBy(g => g.Key.Length).Take(4).Select(g => g.Key)];
    }

    protected override string Now() => Working ? "Deleting…" : _at.Total == 0 ? $"Looking… {Interlocked.Read(ref _at.Files):N0} files" : $"Comparing… {Fmt.Size(Interlocked.Read(ref _at.Done))} of {Fmt.Size(Interlocked.Read(ref _at.Total))}";

    protected override async Task Find(CancellationToken stop)
    {
        (_found, _rows) = ([], []);
        var (at, least) = (_at = new(), _least);
        var found = await Task.Run(() => Dupes.Find(_root, least, at, stop), stop);
        stop.ThrowIfCancellationRequested();
        _found = found;
        var cut = _root.TrimEnd('\\').Length + 1;
        foreach (var g in found)
            _rows[g] = [.. g.Files.Select((f, i) => new Row(f, g)
            {
                Head = i == 0 ? $"{Names(g)}   ·   {g.Files.Count:N0} copies of {Fmt.Size(g.Size)}" : null,
                Text = f.Path[cut..], Left = Fmt.Date(f.Modified.ToLocalTime()), Turned = Turn
            })];
        List.ItemsSource = found.SelectMany(g => _rows[g]).ToList();
        _places = Spread(found.SelectMany(g => g.Files).Select(f => f.Path));
        Offer();
        Tick();
    }

    private static string Names(Dupes.Group g)
    {
        var all = g.Files.Select(f => Path.GetFileName(f.Path)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return all.Count == 1 ? all[0] : $"{all[0]}, also called {all[1]}{(all.Count > 2 ? " and others" : "")}";
    }

    /// <summary>The last one without a tick: another one has to stay in its place.</summary>
    private void Turn(ToolRow r)
    {
        if (_many) return;
        if (r.Ticked && _rows[((Row)r).Group].TrueForAll(x => x.Ticked))
        {
            _many = true;
            r.Ticked = false;
            _many = false;
            Status.Text = "One of them has to stay.";
            return;
        }
        Say(_rows[((Row)r).Group]);
        Count();
    }

    /// <summary>Beside each: what happens to it. Nothing, as long as nothing in its group is ticked.</summary>
    private void Say(List<Row> all)
    {
        _many = true;
        var any = all.Exists(r => r.Ticked);
        foreach (var r in all) r.Set(!any ? "" : r.Ticked ? "delete" : "keep", true, r.Ticked);
        _many = false;
    }

    private void Tick()
    {
        foreach (var all in _rows.Values)
        {
            // of equally old ones the one with the shortest way: the others are more likely the copies
            var by = all.OrderBy(r => r.File.Path.Length).ToList();
            Func<Row, bool>? stays = null;
            if (_keep == 1 && by.MaxBy(r => r.File.Modified) is { } n) stays = r => r == n;
            else if (_keep == 2 && by.MinBy(r => r.File.Modified) is { } o) stays = r => r == o;
            else if (_keep > 2 && _places[_keep - 3] + "\\" is var place && by.Find(r => r.File.Path.StartsWith(place, StringComparison.OrdinalIgnoreCase)) is not null) stays = r => r.File.Path.StartsWith(place, StringComparison.OrdinalIgnoreCase);
            _many = true;
            foreach (var r in all) r.Ticked = stays is not null && !stays(r);
            Say(all);
        }
        Count();
    }

    private List<Row> Ticked => [.. _rows.Values.SelectMany(r => r).Where(r => r.Ticked)];

    protected override void Count()
    {
        if (Working) return;
        var on = Ticked;
        Status.Text = _found.Count == 0 ? "No duplicates here." : on.Count == 0
            ? $"{(_found.Count == 1 ? "1 file is" : $"{_found.Count:N0} files are")} there more than once. Without the extra copies {Fmt.Size(_found.Sum(g => g.Wasted))} would be free."
            : $"{Files(on.Count)} to delete, which frees {Fmt.Size(on.Sum(r => r.File.Size))}.";
        var what = on.Count == 0 ? "Delete" : "Delete " + Files(on.Count);
        Do.Content = Ui.IconText(G.Delete, what);
        Do.ToolTip = Fast.Fixed(_root[..2]) ? "Into the Recycle Bin" : "For good: this drive has no Recycle Bin. You are asked first.";
        Ui.AutomationName(Do, what);
        Do.IsEnabled = on.Count > 0;
    }

    protected override async Task Act()
    {
        var on = Ticked;
        // both the one that goes and one that stays must still be what they were
        var go = await Task.Run(() => on.Where(r => Dupes.Unchanged(r.File) && _rows[r.Group].Exists(x => !x.Ticked && Dupes.Unchanged(x.File))).Select(r => r.File.Path).ToList());
        if (go.Count < on.Count) Dialog.Tell(this, "Some of them changed", $"{Files(on.Count - go.Count)} changed or went away since they were compared. They are left alone.");
        if (go.Count == 0) return;
        var forGood = !Fast.Fixed(_root[..2]);
        if (forGood && !Ops.Quiet && !Dialog.Confirm(this, $"Delete {Files(go.Count)} for good?", "This drive has no Recycle Bin, so they can't be brought back. One of each group stays.", "Delete for good")) return;
        var r = await Ops.Delete(Handle, go, forGood);
        Main.Say(r.Done ? $"{Files(go.Count)} {(forGood ? "deleted" : "moved to the Recycle Bin")}" : "Not all of them were deleted", undo: !forGood && r.Steps.Count > 0);
    }

    protected override void Show(ToolRow r) { var p = ((Row)r).File.Path; Main.ActivePane.Go(Path.GetDirectoryName(p)!, p); }
}
