using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FileDeck;

// What the app asks of a window, and the pictures a test copy takes of itself.
internal sealed partial class MainWindow
{
    /// <summary>For other programs: to the tab that shows this folder already, into an empty one, or in a new one.</summary>
    public void OpenHere(string path, string? select)
    {
        path = FileDeck.Files.Places.Tidy(path);
        if (_tabs.Find(t => t.Right is null && !t.Left.Searching && Shell.Ops.Same(t.Left.Path, path)) is { } there) { Show(there); if (select is not null) there.Left.Go(path, select); }
        else if (_tab is { Right: null, Left: { Path: Pane.Home, Searching: false } }) _tab.Left.Go(path, select);
        else NewTab(path, select: select);
    }

    public void Front()
    {
        if (WindowState == WindowState.Minimized) WindowState = Store.Current.Maximized ? WindowState.Maximized : WindowState.Normal;
        Activate();
    }

    public void Repaint() { foreach (var p in All()) p.Repaint(); }

    /// <summary>Goes through the pages with the folder FILEDECK_PICTURES and draws the window's content into files.</summary>
    public async Task TakePictures(string to)
    {
        Directory.CreateDirectory(to);
        var from = Environment.GetEnvironmentVariable("FILEDECK_PICTURES") ?? Path.GetTempPath();
        from = FileDeck.Files.Places.Tidy(from);
        async Task Shot(string name, int wait = 900)
        {
            await Task.Delay(wait);
            UpdateLayout();
            var root = (FrameworkElement)Content;
            var draw = new DrawingVisual();
            using (var c = draw.RenderOpen())
            {
                c.DrawRectangle(Background, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
                c.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            }
            var image = new RenderTargetBitmap((int)(root.ActualWidth * 1.25), (int)(root.ActualHeight * 1.25), 120, 120, PixelFormats.Pbgra32);
            image.Render(draw);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using var file = File.Create(Path.Combine(to, name + ".png"));
            png.Save(file);
        }
        try
        {
            await Shot("home", 1500);
            _tab.Active.Go(from);
            await Shot("details");
            _tab.Active.SetView(2);
            await Shot("tiles", 1800);
            _tab.Active.SetView(0);
            if (Directory.GetFiles(from).FirstOrDefault(f => f.EndsWith(".png") || f.EndsWith(".jpg")) is { } p) { _tab.Active.Refresh(p); await Shot("preview", 1800); }
            if (Directory.GetFiles(from).FirstOrDefault(f => f.EndsWith(".txt") || f.EndsWith(".md")) is { } x) { _tab.Active.Refresh(x); await Shot("text"); }
            if (Directory.GetFiles(from).FirstOrDefault(f => FileDeck.Files.Arc.Ends.Contains(Path.GetExtension(f))) is { } z) { _tab.Active.Go(z + "|"); await Shot("archive", 1500); _tab.Active.Go(from); await Shot("back"); }
            _tab.Active.Rename();
            await Shot("rename", 500);
            _tab.Active.FocusList();
            Beside(Directory.GetDirectories(from).FirstOrDefault() ?? from);
            await Shot("two");
            ToggleSplit();
            _tab.Active.SearchFor("e");
            await Shot("search", 1500);
            _tab.Active.Go(Path.Combine(from, "not there"));
            await Shot("missing");
        }
        catch (Exception e) { File.WriteAllText(Path.Combine(to, "failed.txt"), e.ToString()); }
        Close();
    }

}
