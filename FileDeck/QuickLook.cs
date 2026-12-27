using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FileDeck.Files;
using FileDeck.Shell;

namespace FileDeck;

/// <summary>A large look at a file without opening it: Space opens and closes it, the arrow keys go on to the next one.
/// Pictures, text, films and music; of everything else the picture Windows has of it.</summary>
internal sealed class QuickLook : Window
{
    private static readonly HashSet<string> Films = [".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".m4v", ".mpg", ".mpeg", ".3gp"], Sounds = [".mp3", ".wav", ".m4a", ".wma", ".flac", ".aac", ".ogg", ".opus"];
    private readonly Pane _pane;
    private readonly Border _stage = new() { Margin = new Thickness(16, 0, 16, 0) };
    private readonly TextBlock _name = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }, _facts = Ui.Muted("", 12.5);
    private readonly DispatcherTimer _time = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private MediaElement? _media;
    private int _turn;

    public QuickLook(Window owner, Pane pane)
    {
        (_pane, Owner) = (pane, owner);
        (WindowStyle, ShowInTaskbar, ResizeMode, Title) = (WindowStyle.None, false, ResizeMode.NoResize, "Quick look");
        SetResourceReference(BackgroundProperty, "Panel");
        SourceInitialized += (_, _) => { var round = 2; _ = DwmSetWindowAttribute(new System.Windows.Interop.WindowInteropHelper(this).Handle, 33, ref round, 4); };
        FontFamily = owner.FontFamily;
        SetResourceReference(ForegroundProperty, "Text");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        (Width, Height) = (Math.Max(560, owner.ActualWidth * 0.8), Math.Max(400, owner.ActualHeight * 0.88));
        var top = new DockPanel { Margin = new Thickness(16, 10, 10, 8) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Ui.IconButton(G.Open, "Open", () => { Close(); _pane.OpenSelected(); }, 14, "Open (Enter)"));
        buttons.Children.Add(Ui.IconButton(G.Close, "Close", Close, 12, "Close (Space)"));
        DockPanel.SetDock(buttons, Dock.Right);
        top.Children.Add(buttons);
        top.Children.Add(_name);
        var all = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(_facts, Dock.Bottom);
        _facts.Margin = new Thickness(16, 8, 16, 12);
        all.Children.Add(top);
        all.Children.Add(_facts);
        all.Children.Add(_stage);
        Content = all;
        top.MouseLeftButtonDown += (_, _) => DragMove();
        top.Background = Brushes.Transparent;
        PreviewKeyDown += Keys;
        _time.Tick += (_, _) => ShowTime();
        Deactivated += (_, _) => { if (IsLoaded && !_closing) Close(); };
        Closing += (_, _) => { _closing = true; Silence(); };
        Loaded += (_, _) => { Focus(); Look(); };
    }

    private bool _closing;
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int what, ref int value, int size);

    private void Keys(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Space or Key.Escape: Close(); break;
            case Key.Enter: Close(); _pane.OpenSelected(); break;
            case Key.Down or Key.Right: _pane.Next(1); Look(); break;
            case Key.Up or Key.Left: _pane.Next(-1); Look(); break;
            case Key.PageDown when _stage.Child is PdfPages p: p.PageDown(); break;
            case Key.PageUp when _stage.Child is PdfPages p: p.PageUp(); break;
            case Key.P when _media is not null: Play(!_playing); break;
            default: e.Handled = false; break;
        }
    }

    private bool _playing;
    private void Play(bool on) { _playing = on; if (on) _media?.Play(); else _media?.Pause(); ShowTime(); }

    private void Silence()
    {
        var old = _stage.Child;
        _stage.Child = null;
        (old as IDisposable)?.Dispose();
        _time.Stop();
        _media?.Close();
        _media = null;
    }

    private async void Look()
    {
        var turn = ++_turn;
        Silence();
        if (_pane.Selected is not [var e, ..]) { Close(); return; }
        _name.Text = e.Name;
        _facts.Text = $"{e.Type}  ·  {(e.Folder ? "" : Fmt.Size(e.Size) + "  ·  ")}{Fmt.Date(e.Modified)}";
        try
        {
            if (Arc.Is(e.Path)) { var packed = e; e = await Task.Run(() => Preview.Unpacked(packed, 400L << 20)); if (turn != _turn) return; }
            var plain = !e.Folder && !e.Online;
            if (plain && (Films.Contains(e.Extension) || Sounds.Contains(e.Extension))) { Media(e); return; }
            if (plain && Preview.IsPicture(e) && await Task.Run(() => Preview.Picture(e.Path, 3000)) is var (image, w, h))
            {
                if (turn != _turn) return;
                Put(image);
                _facts.Text += $"  ·  {w:N0} × {h:N0}";
                return;
            }
            if (plain && await Task.Run(() => Preview.Words(e.Path)) is { } text)
            {
                if (turn != _turn) return;
                var box = new TextBox { Text = text, IsReadOnly = true, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 13, Background = Brushes.Transparent, BorderThickness = new Thickness(0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top };
                Ui.AutomationName(box, "Text of the file");
                _stage.Child = box;
                return;
            }
            if (plain && e.Extension == ".pdf" && await Task.Run(() => Pdf.Open(e.Path)) is { } pdf)
            {
                if (turn != _turn || _closing) { pdf.Dispose(); return; }
                _stage.Child = new PdfPages(pdf);
                _facts.Text += $"  ·  {pdf.Pages:N0} {(pdf.Pages == 1 ? "page" : "pages")}";
                return;
            }
            var large = await Pictures.Large(e.Path, 512, e.Online);
            if (turn != _turn || _closing) return;
            Put(large);
            if (!plain || await Task.Run(() => DocView.For(e.Extension) is { } x && !DocView.Foreign(e.Path) ? x : (Guid?)null) is not { } by) return;
            await Task.Delay(200);
            if (turn != _turn || _closing) return;
            var view = new DocView(e.Path, by);
            view.Shown += ok => { if (!ok && _stage.Child == view) { Silence(); Put(large); } };
            _stage.Child = view;
        }
        catch (Exception x) { Log.Write(x, "Quick look"); }
    }

    private void Put(ImageSource? image) => _stage.Child = image is null ? null : new Image { Source = image, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };

    private Slider? _bar;
    private TextBlock? _clock;
    private bool _own;

    private void Media(Entry e)
    {
        var m = _media = new MediaElement { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, Source = new Uri(e.Path), Stretch = Stretch.Uniform, Volume = 0.6 };
        _bar = new Slider { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0), IsMoveToPointEnabled = true, Focusable = false };
        Ui.AutomationName(_bar, "Position");
        _bar.ValueChanged += (_, _) => { if (!_own && _media is not null) _media.Position = TimeSpan.FromSeconds(_bar.Value); };
        _clock = Ui.Muted("", 12.5);
        _clock.VerticalAlignment = VerticalAlignment.Center;
        var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var play = Ui.IconButton(G.Pause, "Play or pause", () => { }, 15, "Play or pause (P)");
        play.Click += (_, _) => { Play(!_playing); play.Content = Ui.Glyph(_playing ? G.Pause : G.Play, 15, Ui.R("Text")); };
        row.Children.Add(play);
        DockPanel.SetDock(_clock, Dock.Right);
        row.Children.Add(_clock);
        row.Children.Add(_bar);
        var all = new DockPanel();
        DockPanel.SetDock(row, Dock.Bottom);
        all.Children.Add(row);
        if (Sounds.Contains(e.Extension))
        {
            var g = new Grid();
            var note = Ui.Glyph(G.Music, 96);
            note.HorizontalAlignment = HorizontalAlignment.Center;
            g.Children.Add(note);
            g.Children.Add(m);
            all.Children.Add(g);
        }
        else all.Children.Add(m);
        m.MediaOpened += (_, _) => { if (m.NaturalDuration.HasTimeSpan && _bar is not null) _bar.Maximum = m.NaturalDuration.TimeSpan.TotalSeconds; ShowTime(); };
        m.MediaFailed += async (_, _) => { if (_media != m) return; Silence(); var turn = _turn; var large = await Pictures.Large(e.Path, 512, false); if (turn == _turn) Put(large); };
        m.MediaEnded += (_, _) => { m.Position = default; Play(false); };
        _stage.Child = all;
        Play(true);
        _time.Start();
    }

    private void ShowTime()
    {
        if (_media is not { NaturalDuration.HasTimeSpan: true } m || _bar is null || _clock is null) return;
        _own = true;
        _bar.Value = m.Position.TotalSeconds;
        _own = false;
        static string T(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
        _clock.Text = $"{T(m.Position)} / {T(m.NaturalDuration.TimeSpan)}";
    }
}
