using System.Windows;
using System.Windows.Controls;
using System.Windows.Shell;
using System.Windows.Threading;
using FileDeck.Shell;

namespace FileDeck;

/// <summary>What is being copied, moved or deleted right now: how far it is, how long it still takes, and a way to hold it up
/// or end it. It only shows for work somebody would wait for.</summary>
internal sealed class JobsBar : StackPanel
{
    private sealed record Row(Border Box, TextBlock Title, TextBlock Share, ProgressBar Bar, TextBlock Left, TextBlock File, TextBlock Rest, Button Pause, Button Skip);
    private readonly Dictionary<Job, Row> _rows = [];
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly Dictionary<Job, long> _seen = [];
    private readonly TaskbarItemInfo _button = new();

    private readonly MainWindow _window;

    public JobsBar(MainWindow window)
    {
        _window = window;
        window.TaskbarItemInfo = _button;
        (HorizontalAlignment, VerticalAlignment, Width, Margin) = (HorizontalAlignment.Right, VerticalAlignment.Bottom, 380, new Thickness(0, 0, 16, 44));
        _tick.Tick += (_, _) => Look();
        SizeChanged += (_, _) => _window.OverPreview(ActualHeight);
        void Began() => Dispatcher.BeginInvoke(_tick.Start);
        Job.Began += Began;
        Children.Add(_notes);
        void Changed() => Dispatcher.BeginInvoke(LookAgain);
        Unfinished.Changed += Changed;
        window.Loaded += (_, _) => LookAgain();
        window.Closed += (_, _) => { Job.Began -= Began; Unfinished.Changed -= Changed; _tick.Stop(); };
    }

    // copies that stopped and can go on
    private readonly StackPanel _notes = new();
    private readonly HashSet<string> _later = [];

    public async void LookAgain()
    {
        var all = await Task.Run(Unfinished.Ready);
        _notes.Children.Clear();
        foreach (var n in all.Where(n => !_later.Contains(n.Id)).TakeLast(3))
        {
            var name = n.Paths.Count == 1 ? $"\"{System.IO.Path.GetFileName(n.Paths[0])}\"" : Fmt.Items(n.Paths.Count);
            var page = new StackPanel();
            var top = new DockPanel();
            var hide = Ui.IconButton(G.Close, "Not now", () => { _later.Add(n.Id); LookAgain(); }, 11, "Not now (it's offered again when FileDeck starts)");
            (hide.Width, hide.Height) = (28, 26);
            DockPanel.SetDock(hide, Dock.Right);
            top.Children.Add(hide);
            top.Children.Add(new TextBlock { Text = $"{(n.Move ? "Moving" : "Copying")} {name} to {Files.Places.NameOf(n.Folder)} isn't finished", FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            page.Children.Add(top);
            page.Children.Add(Ui.Muted(n.Done > 0 ? $"{n.Done:N0} of {n.Of:N0} files are there. The others can follow." : $"{n.Of:N0} files. What is there already isn't copied again.", 12, new Thickness(0, 2, 0, 8)));
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var go = Ui.Button(G.Play, "Go on", () => _window.GoOn(n), "AccentButton");
            var drop = Ui.Button(G.Close, "Forget it", () => Unfinished.Forget(n.Id), tip: "What was copied stays");
            foreach (var b in new[] { go, drop }) { b.Margin = new Thickness(0, 0, 8, 0); b.Focusable = false; row.Children.Add(b); }
            page.Children.Add(row);
            var box = Ui.CardBorder(page, new Thickness(14, 8, 8, 12));
            box.Margin = new Thickness(0, 8, 0, 0);
            _notes.Children.Add(box);
        }
    }

    private void Look()
    {
        var now = Job.Now;
        foreach (var gone in _rows.Keys.Except(now).ToList())
        {
            gone.Learn();
            Children.Remove(_rows[gone].Box); _rows.Remove(gone);
        }
        foreach (var j in now)
        {
            if (!_rows.TryGetValue(j, out var row))
            {
                // at once when it will take a while; what is over in a moment needs no panel
                if (!_seen.TryGetValue(j, out var since)) _seen.Add(j, since = Environment.TickCount64);
                if (Environment.TickCount64 - since < 500 && (j.Counting || j.Left() < 2) && !j.Waiting && !j.Paused) continue;
                _rows[j] = row = Make(j);
                Children.Add(row.Box);
            }
            row.Title.Text = j.Title;
            row.Skip.Visibility = j.Checking && !j.Skipped ? Visibility.Visible : Visibility.Collapsed;
            row.Bar.Value = j.Share;
            row.Share.Text = j.Counting ? "" : $"{Math.Floor(j.Share * 100):0} %";
            row.Left.Text = j.Counting ? $"Counting…  {Fmt.Items(j.Found)}" : j.Waiting ? "Waits for the one before it" : j.Paused ? "Held up" : Clock(j.Left());
            row.File.Text = j.Counting || j.At is null ? "" : j.Hands > 1 ? $"{j.At}  and {j.Hands - 1} more at once" : j.At;
            row.File.Visibility = row.File.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            row.Rest.Text = j.Counting ? "" : Words(j);
            row.Pause.Content = Ui.Glyph(j.Paused ? G.Play : G.Pause, 12, Ui.R("Text"));
            row.Pause.ToolTip = j.Paused ? "Go on" : "Hold it up";
        }
        var shown = _rows.Count > 0;
        _button.ProgressState = !shown ? TaskbarItemProgressState.None : _rows.Keys.All(j => j.Paused) ? TaskbarItemProgressState.Paused : TaskbarItemProgressState.Normal;
        if (shown) _button.ProgressValue = _rows.Keys.Average(j => j.Share);
        if (now.Count == 0) { _tick.Stop(); _seen.Clear(); }
    }

    /// <summary>"15 of 145 files done · 2.61 GB of 11.2 GB · 9.44 MB/s"</summary>
    internal static string Words(Job j)
    {
        var parts = new List<string> { $"{j.Files:N0} of {j.TotalFiles:N0} {(j.TotalFiles == 1 ? "file" : "files")} done" };
        if (j.Total > 0) parts.Add($"{Fmt.Size(j.Done)} of {Fmt.Size(j.Total)}");
        var s = j.Time.TotalSeconds;
        if (s > 1 && j.Done > 0) parts.Add(Fmt.Size((long)(j.Done / s)) + "/s");
        return string.Join("  ·  ", parts);
    }

    /// <summary>In words, and no more exact than it can be.</summary>
    internal static string Clock(double left)
    {
        if (left < 4) return "A few seconds left";
        if (left < 57) return $"About {Math.Ceiling(left / 5) * 5:0} seconds left";
        var m = (int)Math.Round(left / 60);
        if (m < 60) return m <= 1 ? "About 1 minute left" : $"About {m} minutes left";
        if (m > 120) m = (m + 2) / 5 * 5;
        var h = m / 60;
        return $"About {h} {(h == 1 ? "hour" : "hours")}{(m % 60 > 0 ? $" and {m % 60} minutes" : "")} left";
    }

    private static Row Make(Job j)
    {
        var title = new TextBlock { Text = j.Title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var pause = Ui.IconButton(G.Pause, "Hold it up", () => j.Pause(!j.Paused), 12);
        var stop = Ui.IconButton(G.Close, "Stop", j.Stop, 11, "Stop. What is done stays, and can be undone.");
        var top = new DockPanel();
        foreach (var b in new[] { stop, pause }) { (b.Width, b.Height) = (28, 26); DockPanel.SetDock(b, Dock.Right); top.Children.Add(b); }
        top.Children.Add(title);
        var bar = new ProgressBar { Maximum = 1, Height = 5, Margin = new Thickness(0, 6, 0, 6) };
        Ui.AutomationName(bar, j.Title);
        var (share, left, file, rest) = (Ui.Muted("", 12.5), new TextBlock { FontSize = 12.5 }, Ui.Muted("", 12, new Thickness(0, 3, 0, 0)), Ui.Muted("", 12, new Thickness(0, 3, 0, 0)));
        (file.TextWrapping, file.TextTrimming) = (TextWrapping.NoWrap, TextTrimming.CharacterEllipsis);
        var line = new DockPanel();
        DockPanel.SetDock(share, Dock.Right);
        line.Children.Add(share);
        line.Children.Add(left);
        var all = new StackPanel();
        all.Children.Add(top);
        all.Children.Add(bar);
        foreach (var x in new UIElement[] { line, file, rest }) all.Children.Add(x);
        var skip = Ui.Button(G.Check, "Everything is copied. Skip the check", j.Skip, tip: "The copies are there. FileDeck is reading them back to compare them with the originals; Settings has when it does that.");
        (skip.Margin, skip.HorizontalAlignment, skip.Focusable, skip.Visibility) = (new Thickness(0, 8, 0, 0), HorizontalAlignment.Left, false, Visibility.Collapsed);
        all.Children.Add(skip);
        var box = Ui.CardBorder(all, new Thickness(14, 8, 8, 10));
        box.Margin = new Thickness(0, 8, 0, 0);
        return new(box, title, share, bar, left, file, rest, pause, skip);
    }
}
