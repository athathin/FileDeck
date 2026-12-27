using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FileDeck.Files;
using FileDeck.Shell;

namespace FileDeck;

/// <summary>What is selected: its picture or its text, and the facts about it.</summary>
internal sealed class Preview : Border
{
    private const int MostText = 64 * 1024;
    private static readonly HashSet<string> Kinds = [".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".ico", ".heic", ".jfif", ".avif"];

    private readonly StackPanel _facts = new() { Margin = new Thickness(16, 10, 16, 14) };
    private readonly Border _picture = new() { Margin = new Thickness(12, 12, 12, 0) };
    private CancellationTokenSource _stop = new();
    private readonly DispatcherTimer _soon = new() { Interval = TimeSpan.FromMilliseconds(90) };
    private Pane? _pane;
    private string _shown = "";

    public Preview(MainWindow window)
    {
        CornerRadius = new CornerRadius(10);
        SetResourceReference(BackgroundProperty, "Panel");
        var all = new DockPanel();
        DockPanel.SetDock(_facts, Dock.Bottom);
        all.Children.Add(_facts);
        all.Children.Add(_picture);
        Child = all;
        ClipToBounds = true;
        // going down a list with the arrow keys must not load every file on the way
        _soon.Tick += (_, _) => { _soon.Stop(); Load(); };
        window.Closed += (_, _) => { _stop.Cancel(); _soon.Stop(); Clear(); };
        SizeChanged += (_, _) => Room = Room;
        _facts.SizeChanged += (_, _) => Room = Room;
    }

    /// <summary>What was shown lets go of its file.</summary>
    public void Clear()
    {
        var old = _picture.Child;
        _picture.Child = null;
        (old as IDisposable)?.Dispose();
    }

    /// <summary>So much at the bottom is covered by the panel with the copies. A document lies on top of everything, so it makes room.</summary>
    public double Room
    {
        get;
        set { field = value; _picture.Margin = new Thickness(12, 12, 12, _picture.Child is DocView && value > 0 ? Math.Max(0, value + 40 - _facts.ActualHeight) : 0); }
    }

    public void Show(Pane pane)
    {
        _pane = pane;
        if (!Store.Current.PreviewOpen) { _stop.Cancel(); _shown = ""; Clear(); return; }
        _soon.Stop();
        _soon.Start();
    }

    public void Again() { _shown = ""; if (_pane is not null) Show(_pane); }

    private async void Load()
    {
        if (_pane is null) return;
        var chosen = _pane.Selected;
        if (chosen.Count == 0 && _pane.HasFolder && Entry.At(_pane.Path) is { } here) chosen = [here];
        var state = string.Join('|', chosen.Take(50).Select(e => $"{e.Path}*{e.Modified.Ticks}*{e.Size}")) + chosen.Count;
        if (state == _shown) return;
        _shown = state;
        _stop.Cancel();
        _stop = new();
        var stop = _stop.Token;
        _facts.Children.Clear();
        Clear();
        if (chosen.Count == 0) { _facts.Children.Add(Ui.Muted("Select a file to see it here.")); return; }

        if (chosen.Count > 1)
        {
            _facts.Children.Add(Ui.Heading($"{chosen.Count:N0} items", 15));
            Measure(chosen, stop);
            return;
        }
        var e = chosen[0];
        var name = Ui.Heading(e.Name, 15);
        _facts.Children.Add(name);
        Fact("Type", e.Type);
        if (e.Folder && e.Path.Length > 3 && !Far.Shell(e.Path) && !Arc.Is(e.Path)) Measure(chosen, stop);
        else if (!e.Folder) Fact("Size", Fmt.Size(e.Size));
        var deleted = _pane.Path == Far.Bin;
        if (deleted) Fact("Was in", e.Where);
        Fact(deleted ? "Deleted" : "Changed", Fmt.Date(e.Modified));
        if (!deleted && !Arc.Is(e.Path)) Fact("Made", Fmt.Date(e.Created));
        if (Far.Shell(e.Path)) Fact("Where", "On the phone. Opening it fetches it.");
        else if (e.Online) Fact("Where", "Only in the cloud. Opening it downloads it.");

        try
        {
            if (e.Path == chosen[0].Path && !Arc.Is(e.Path)) Details(e, stop);
            if (Arc.Is(e.Path)) e = await Task.Run(() => Unpacked(e, 24 << 20), stop);
            if (stop.IsCancellationRequested) return;
            if (!e.Folder && !e.Online && IsPicture(e) && await Task.Run(() => Picture(e.Path), stop) is var (image, w, h))
            {
                if (stop.IsCancellationRequested) return;
                Put(image);
                Fact("Picture", $"{w:N0} × {h:N0}");
                return;
            }
            if (!e.Folder && !e.Online && await Task.Run(() => Words(e.Path), stop) is { } text)
            {
                if (stop.IsCancellationRequested) return;
                var box = new TextBox { Text = text, IsReadOnly = true, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, BorderThickness = new Thickness(0), Background = Brushes.Transparent, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(4) };
                Ui.AutomationName(box, "Text of the file");
                _picture.Child = box;
                return;
            }
            var plain = !e.Folder && !e.Online;
            if (plain && e.Extension == ".pdf" && await Task.Run(() => Pdf.Open(e.Path)) is { } pdf)
            {
                if (stop.IsCancellationRequested) { pdf.Dispose(); return; }
                _picture.Child = new PdfPages(pdf);
                Fact("Pages", $"{pdf.Pages:N0}");
                return;
            }
            var large = await Shell.Pictures.Large(e.Path, 256, e.Online);
            if (stop.IsCancellationRequested) return;
            if (large is not null) Put(large);
            if (plain && await Task.Run(() => DocView.For(e.Extension)) is { } by && !stop.IsCancellationRequested) await Document(e, by, stop);
        }
        catch (OperationCanceledException) { }
        catch (Exception x) { Log.Write(x, "Preview"); }
    }

    /// <summary>Its own program draws it, in place of the picture that is there already.</summary>
    private async Task Document(Entry e, Guid by, CancellationToken stop)
    {
        if (await Task.Run(() => DocView.Foreign(e.Path)))
        {
            if (stop.IsCancellationRequested) return;
            _facts.Children.Add(Ui.Muted("It came from the internet or a mail, so it isn't opened here by itself.", 12, new Thickness(0, 10, 0, 6)));
            Button b = null!;
            b = Ui.LeftButton(G.Preview, "Show it anyway", () => { b.IsEnabled = false; Draw(e, by); });
            _facts.Children.Add(b);
            return;
        }
        // Word and the others take a while to start: not for files that are only passed by
        await Task.Delay(300, stop);
        Draw(e, by);
    }

    private void Draw(Entry e, Guid by)
    {
        var before = _picture.Child;
        var view = new DocView(e.Path, by);
        view.Shown += ok => { if (!ok && _picture.Child == view) { Clear(); _picture.Child = before; } };
        _picture.Child = view;
        Room = Room;
    }

    /// <summary>What the file says about itself: a song's artist, when a photo was taken.</summary>
    private async void Details(Entry e, CancellationToken stop)
    {
        if (e.Folder || e.Online || Far.Is(e.Path)) return;
        var facts = await Com.Apart(() => Facts.Look(e.Path));
        if (stop.IsCancellationRequested) return;
        foreach (var c in Facts.Columns)
            if (c.By is not (SortBy.Dimensions or SortBy.Pages or SortBy.Rate) && facts.TryGetValue(c.By, out var f) && !(c.By == SortBy.Author && facts.ContainsKey(SortBy.Artist))) Fact(c.By == SortBy.Taken ? "Taken" : c.Label, f.Text.Length > 120 ? f.Text[..120] + "…" : f.Text);
        if (_pane is { } pane && Facts.Editable(e)) _facts.Children.Add(Ui.LeftButton(G.Edit, "Edit details", () => pane.EditDetails(e), margin: new Thickness(0, 12, 0, 0)));
    }

    /// <summary>What is in an archive is looked at through a copy; what is too large, or locked, only by its icon.</summary>
    internal static Entry Unpacked(Entry e, long most)
    {
        try { if (!e.Folder && Arc.Local(e.Path, most, ask: false) is { } file && Entry.At(file) is { } real) return real; }
        catch (Exception x) when (x is System.IO.IOException or InvalidDataException or UnauthorizedAccessException) { }
        return Entry.At(Arc.StandIn(e)) ?? e;
    }

    private void Put(ImageSource image) => _picture.Child = new Image { Source = image, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, VerticalAlignment = VerticalAlignment.Center };

    private TextBlock Fact(string label, string value)
    {
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        var l = Ui.Muted(label, 12.5);
        l.Width = 74;
        row.Children.Add(l);
        var v = new TextBlock { Text = value, FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
        row.Children.Add(v);
        _facts.Children.Add(row);
        return v;
    }

    /// <summary>Folders are counted while one waits; going on to something else ends it.</summary>
    private async void Measure(List<Entry> all, CancellationToken stop)
    {
        var folders = all.Where(e => e.Folder).Select(e => e.Path).ToList();
        var files = all.Where(e => !e.Folder).ToList();
        var own = files.Sum(e => e.Size);
        var size = Fact("Size", folders.Count > 0 ? "Counting…" : Fmt.Size(own));
        if (folders.Count == 0) return;
        var inside = Fact("Inside", "");
        try
        {
            // most folders are only passed by
            await Task.Delay(250, stop);
            var (bytes, count, below) = await Task.Run(() => Listing.Measure(folders, stop, (b, n) => Dispatcher.BeginInvoke(() =>
            {
                if (!stop.IsCancellationRequested && size.Tag is null) (size.Text, inside.Text) = (Fmt.Size(own + b) + "…", $"{n + files.Count:N0} files…");
            })), stop);
            if (stop.IsCancellationRequested) return;
            size.Tag = "done";
            (size.Text, inside.Text) = (Fmt.Size(own + bytes), $"{count + files.Count:N0} {(count + files.Count == 1 ? "file" : "files")}, {below:N0} {(below == 1 ? "folder" : "folders")}");
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Log.Write(e, "Measure"); size.Text = "Couldn't be counted"; }
    }

    public static bool IsPicture(Entry e) => Kinds.Contains(e.Extension) && e.Size < 200L << 20;

    internal static (ImageSource Image, int W, int H)? Picture(string path, int most = 1400)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var frame = BitmapDecoder.Create(file, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            var (w, h) = (frame.PixelWidth, frame.PixelHeight);
            var turn = Turn(frame.Metadata as BitmapMetadata);
            file.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.StreamSource = file;
            // no more of it than fits, whatever its shape
            if (w > h) image.DecodePixelWidth = Math.Min(w, most); else image.DecodePixelHeight = Math.Min(h, most);
            image.Rotation = turn;
            image.EndInit();
            image.Freeze();
            return turn is Rotation.Rotate90 or Rotation.Rotate270 ? (image, h, w) : (image, w, h);
        }
        catch { return null; }   // Windows' own thumbnail is tried next
    }

    /// <summary>How the phone was held.</summary>
    private static Rotation Turn(BitmapMetadata? m)
    {
        try
        {
            return m?.GetQuery("System.Photo.Orientation") switch { (ushort)3 => Rotation.Rotate180, (ushort)6 => Rotation.Rotate90, (ushort)8 => Rotation.Rotate270, _ => Rotation.Rotate0 };
        }
        catch { return Rotation.Rotate0; }
    }

    /// <summary>The beginning of a text file; null when it isn't one.</summary>
    internal static string? Words(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bytes = new byte[Math.Min(file.Length, MostText)];
            var n = file.ReadAtLeast(bytes, bytes.Length, false);
            var data = bytes.AsSpan(0, n);
            if (n == 0) return null;
            var text = data switch
            {
                [0xFF, 0xFE, ..] => Encoding.Unicode.GetString(data[2..]),
                [0xFE, 0xFF, ..] => Encoding.BigEndianUnicode.GetString(data[2..]),
                _ => data.Contains((byte)0) || data.StartsWith("%PDF"u8) ? null : Encoding.UTF8.GetString(data).TrimStart('\uFEFF')
            };
            if (text is null || text.AsSpan().Count('\uFFFD') > Math.Max(4, text.Length / 20)) return null;
            return file.Length > MostText ? text + "\n…" : text;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
