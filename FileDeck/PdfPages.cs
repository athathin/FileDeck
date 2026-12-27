using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FileDeck.Shell;

namespace FileDeck;

/// <summary>The pages of a PDF under each other. Only those near the screen are drawn, and those left far behind are let go.</summary>
internal sealed class PdfPages : ScrollViewer, IDisposable
{
    private const int Most = 1000;
    private sealed class Sheet : Border { public int Drawn; public double Shape = 1.414; }

    private readonly Pdf _pdf;
    private readonly StackPanel _all = new();
    private readonly double _widest;
    private bool _busy, _gone;

    public PdfPages(Pdf pdf, double widest = 1000)
    {
        (_pdf, _widest) = (pdf, widest);
        (Focusable, HorizontalScrollBarVisibility, VerticalScrollBarVisibility) = (false, ScrollBarVisibility.Disabled, ScrollBarVisibility.Auto);
        for (var i = 0; i < Math.Min(pdf.Pages, Most); i++)
            _all.Children.Add(new Sheet { Background = Brushes.White, Margin = new Thickness(0, 0, 0, 8), Child = new Image { Stretch = Stretch.Fill } });
        if (pdf.Pages > Most) _all.Children.Add(Ui.Muted($"Only the first {Most:N0} pages are shown here."));
        Content = _all;
        Ui.AutomationName(this, "Pages of the PDF");
        SizeChanged += (_, _) => Fit();
        ScrollChanged += (_, _) => Draw();
    }

    private double Wide => Math.Max(40, Math.Min(_widest, ActualWidth - 14));

    private void Fit()
    {
        foreach (var s in _all.Children.OfType<Sheet>()) (s.Width, s.Height) = (Wide, Wide * s.Shape);
        Draw();
    }

    private async void Draw()
    {
        if (_busy || _gone || ActualWidth < 1) return;
        _busy = true;
        try
        {
            while (!_gone && Next() is var (index, sheet))
            {
                var pixels = (int)(Wide * VisualTreeHelper.GetDpi(this).DpiScaleX);
                sheet.Drawn = pixels;
                var image = await Task.Run(() => _pdf.Page(index, pixels));
                if (_gone) return;
                if (image is null) continue;
                ((Image)sheet.Child).Source = image;
                sheet.Shape = (double)image.PixelHeight / image.PixelWidth;
                sheet.Height = Wide * sheet.Shape;
            }
        }
        finally { _busy = false; }
    }

    /// <summary>The first one on the screen, or just below it, that isn't drawn as wide as it is now.</summary>
    private (int, Sheet)? Next()
    {
        UpdateLayout();
        var pixels = (int)(Wide * VisualTreeHelper.GetDpi(this).DpiScaleX);
        var (top, i) = (-VerticalOffset, 0);
        (int, Sheet)? next = null;
        foreach (var s in _all.Children.OfType<Sheet>())
        {
            var end = top + s.Height + 8;
            if (end > 0 && top < ViewportHeight * 1.5) { if (next is null && s.Drawn != pixels) next = (i, s); }
            else if (s.Drawn != 0 && (end < -5 * ViewportHeight || top > 6 * ViewportHeight)) { ((Image)s.Child).Source = null; s.Drawn = 0; }
            (top, i) = (end, i + 1);
        }
        return next;
    }

    public void Dispose()
    {
        if (_gone) return;
        _gone = true;
        // (a page may just be drawn: it is waited for, but not by the window)
        _ = Task.Run(_pdf.Dispose);
    }
}
