using System.IO;
using System.Windows;
using System.Windows.Controls;
using FileDeck.Files;
using FileDeck.Shell;

namespace FileDeck;

/// <summary>Two folders beside each other: what only one of them has, what is newer where, and making them alike.</summary>
internal sealed class SyncWindow : ToolWindow
{
    private sealed class Row(Compare.Difference d) : ToolRow { public Compare.Difference D => d; public Compare.Act Act; }

    private readonly TextBlock _what = Ui.Muted("", 12.5, new Thickness(0, 2, 0, 0));
    private string _left, _right;
    private Way _way;
    private Compare.Result? _found;
    private List<Row> _rows = [];
    private long _seen;

    public SyncWindow(MainWindow main, string left, string right) : base(main, "Compare two folders")
    {
        (_left, _right) = (left, right);
        var sides = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        void Names() => (sides.Text, sides.ToolTip) = ($"{Places.NameOf(_left)}   →   {Places.NameOf(_right)}", $"{_left}\n→ {_right}");
        Names();
        var swap = Ui.Button(G.Sync, "Swap sides", () => { (_left, _right) = (_right, _left); Names(); Look(); });
        var head = new DockPanel();
        DockPanel.SetDock(swap, Dock.Right);
        head.Children.Add(swap);
        head.Children.Add(sides);
        Above.Children.Add(head);
        var ways = Ui.Choices("way", ["Update the right side", "Both ways", "Make the right side an exact copy"], 0, i => { _way = (Way)i; Apply(); }, "What to do");
        ways.Margin = new Thickness(0, 10, 0, 0);
        Above.Children.Add(ways);
        Above.Children.Add(_what);
    }

    protected override string Now() => Working ? Job.Now.LastOrDefault() is { } j ? $"{j.Title}: {j.Share:P0}" : "Working…" : $"Comparing… {Interlocked.Read(ref _seen):N0} things looked at";

    protected override async Task Find(CancellationToken stop)
    {
        if (Ops.Same(_left, _right) || Within(_left, _right) || Within(_right, _left)) throw new IOException("One of these folders is the other, or is inside it.");
        _seen = 0;
        _found = null;
        _rows = [];
        var (left, right) = (_left, _right);
        var found = await Task.Run(() => Compare.Folders(left, right, n => Interlocked.Add(ref _seen, n), stop), stop);
        stop.ThrowIfCancellationRequested();
        _found = found;
        _rows = found.All.ConvertAll(d => new Row(d) { Text = d.Below, Left = Side(d.Left), Right = Side(d.Right), Turned = _ => { if (!_many) Count(); } });
        List.ItemsSource = _rows;
        Apply();
    }

    private static bool Within(string a, string b) => a.StartsWith(b.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    private static string Side(Compare.Side? s) => s is { } x ? $"{Fmt.Date(x.Modified.ToLocalTime())}   {Fmt.Size(x.Size)}" : "–";

    private bool _many;
    private void Apply()
    {
        _what.Text = _way switch
        {
            Way.ToRight => "New and newer files go to the right. Nothing is deleted, and what is newer on the right stays.",
            Way.Both => "Each side gets what it hasn't got, and the newer of two files wins. Nothing is deleted.",
            _ => $"The right side becomes the same as the left one: files that are only there are deleted{(Fast.Fixed(_right[..2]) ? " (into the Recycle Bin)" : " for good, as this drive has no Recycle Bin")}."
        };
        _many = true;
        foreach (var r in _rows)
        {
            var (act, on) = Compare.Do(r.D, _way);
            r.Act = act;
            var over = r.D is { Left: not null, Right: not null };
            r.Set(act switch { Compare.Act.Right => over ? "replace →" : "copy →", Compare.Act.Left => over ? "← replace" : "← copy", Compare.Act.Delete => "delete", _ => "stays" }, act != Compare.Act.None, on);
        }
        _many = false;
        Count();
    }

    private (List<string> Left, List<string> Right, List<string> Gone) FoldersToDo() => _found is null ? ([], [], []) :
        (_way == Way.Both ? _found.FoldersRight : [], _found.FoldersLeft, _way == Way.Mirror ? _found.FoldersRight : []);

    protected override void Count()
    {
        if (_found is null || Working) return;
        var on = _rows.Where(r => r.Ticked && r.Act != Compare.Act.None).ToList();
        var (copy, gone) = (on.Where(r => r.Act != Compare.Act.Delete).ToList(), on.Count(r => r.Act == Compare.Act.Delete));
        var (l, r2, g) = FoldersToDo();
        var folders = l.Count + r2.Count + g.Count;
        var bytes = copy.Sum(r => (r.Act == Compare.Act.Right ? r.D.Left : r.D.Right)!.Value.Size);
        var same = $"{Files(_found.Same)} the same on both sides";
        if (_found.LeftOut > 0) same += $", {_found.LeftOut:N0} links and cloud files left out";
        Status.Text = _rows.Count == 0 && folders == 0 ? $"Nothing to do: {same}." : $"{Files(copy.Count)} to copy ({Fmt.Size(bytes)}){(gone > 0 ? $", {Files(gone)} to delete" : "")}.  {same}.";
        Do.Content = Ui.IconText(G.Check, "Do it");
        Ui.AutomationName(Do, "Do it");
        Do.IsEnabled = on.Count + folders > 0;
    }

    protected override async Task Act()
    {
        var on = _rows.Where(r => r.Ticked && r.Act != Compare.Act.None).ToList();
        var gone = on.Where(r => r.Act == Compare.Act.Delete).Select(r => r.D).ToList();
        if (gone.Count > 0 && !Fast.Fixed(_right[..2]) && !Ops.Quiet && !Dialog.Confirm(this, $"Delete {Files(gone.Count)} for good?", $"They are only in {_right}. That drive has no Recycle Bin, so they can't be brought back.", "Delete for good")) return;
        var (left, right, away) = FoldersToDo();
        var o = await Ops.Sync(_left, _right, [.. on.Where(r => r.Act == Compare.Act.Right).Select(r => r.D)], [.. on.Where(r => r.Act == Compare.Act.Left).Select(r => r.D)], gone, left, right, away);
        var words = new List<string>();
        if (o.Report.Lost is { } d) words.Add($"{d} is gone. Compare again when it's back.");
        if (o.Changed > 0) words.Add($"{Files(o.Changed)} changed since the comparing and were left alone.");
        if (o.Failed.Count > 0) words.Add($"{Files(o.Failed.Count)} couldn't be done, as they are in use, protected, or too large for the Recycle Bin:\n{string.Join('\n', o.Failed.Take(8))}{(o.Failed.Count > 8 ? "\n…" : "")}");
        if (words.Count > 0) Dialog.Tell(this, "Not all of it was done", string.Join("\n\n", words));
        else Main.Say($"{Files(o.Report.Copied)} copied{(o.Deleted > 0 ? $", {Files(o.Deleted)} deleted" : "")}{(o.Report.Checked > 0 ? ", all checked" : "")}.");
    }

    protected override void Show(ToolRow r)
    {
        var d = ((Row)r).D;
        var p = Path.Combine(d.Left is null ? _right : _left, d.Below);
        Main.ActivePane.Go(Path.GetDirectoryName(p)!, p);
    }
}
