using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeckUpdates;

namespace FileDeck;

/// <summary>A line with a tick in one of the windows below. <see cref="Head"/> stands above it, where a new group begins.</summary>
internal class ToolRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public string? Head { get; init; }
    public string Text { get; init; } = "";
    public string? Left { get; init; }
    public string? Right { get; init; }
    public bool Can { get; private set; } = true;
    public string Does { get; private set; } = "";
    public bool Ticked { get; set { if (field == value) return; field = value; Tell(nameof(Ticked)); Turned?.Invoke(this); } }
    /// <summary>Somebody ticked it, or took the tick away.</summary>
    public Action<ToolRow>? Turned { get; init; }

    public void Set(string does, bool can, bool ticked)
    {
        (Does, Can, Ticked) = (does, can, ticked);
        Tell(nameof(Does));
        Tell(nameof(Can));
    }
    private void Tell(string what) => PropertyChanged?.Invoke(this, new(what));
}

/// <summary>What comparing folders and finding duplicates have in common: words on top, a long list with ticks, a button below.</summary>
internal abstract class ToolWindow : Window
{
    protected readonly MainWindow Main;
    protected readonly StackPanel Above = new() { Margin = new Thickness(20, 16, 20, 8) };
    protected readonly ListView List = new() { SelectionMode = SelectionMode.Single, BorderThickness = new Thickness(0) };
    protected readonly TextBlock Status = Ui.Muted("", 13);
    protected readonly Button Again, Do;
    private readonly DispatcherTimer _tick;
    protected CancellationTokenSource Stop = new();
    protected IntPtr Handle => new WindowInteropHelper(this).Handle;
    /// <summary>The files are being worked on: nothing else can be begun.</summary>
    protected bool Working { get; private set; }

    protected ToolWindow(MainWindow main, string title)
    {
        (Main, Owner, Title) = (main, main, title);
        (Width, Height, MinWidth, MinHeight) = (980, 680, 620, 400);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = main.FontFamily;
        SetResourceReference(BackgroundProperty, "Bg");
        SetResourceReference(ForegroundProperty, "Text");
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/FileDeck;component/Assets/icon.ico"));
        SourceInitialized += (_, _) => Theme.TitleBar(this);
        List.SetResourceReference(ItemsControl.ItemTemplateProperty, "ToolLine");
        List.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "ToolItem");
        ScrollViewer.SetHorizontalScrollBarVisibility(List, ScrollBarVisibility.Disabled);
        Ui.AutomationName(List, title);

        Again = Ui.Button(G.Refresh, "Look again", Look);
        Do = Ui.Button(G.Check, "", Work, "AccentButton");
        var bottom = new DockPanel { Margin = new Thickness(20, 10, 20, 16) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        Do.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(Again);
        buttons.Children.Add(Do);
        DockPanel.SetDock(buttons, Dock.Right);
        bottom.Children.Add(buttons);
        Status.VerticalAlignment = VerticalAlignment.Center;
        Status.TextWrapping = TextWrapping.Wrap;
        bottom.Children.Add(Status);
        var all = new DockPanel();
        DockPanel.SetDock(Above, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        all.Children.Add(Above);
        all.Children.Add(bottom);
        all.Children.Add(List);
        Content = all;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.F5) Look();
            else if (e.Key == Key.Space && !Working && List.SelectedItem is ToolRow { Can: true } r && Keyboard.FocusedElement is ListViewItem) r.Ticked = !r.Ticked;
            else return;
            e.Handled = true;
        };
        List.MouseDoubleClick += (_, e) => { if (e.OriginalSource is FrameworkElement { DataContext: ToolRow r }) Show(r); };
        _tick = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) => Status.Text = Now(), Dispatcher);
        _tick.Stop();
        Loaded += (_, _) => Look();
        Closed += (_, _) => { Stop.Cancel(); _tick.Stop(); };
    }

    /// <summary>What to say while something is going on.</summary>
    protected abstract string Now();
    protected abstract Task Find(CancellationToken stop);
    protected abstract Task Act();
    protected abstract void Show(ToolRow r);
    /// <summary>Says what the ticks come to, and what the button would do.</summary>
    protected abstract void Count();

    protected async void Look()
    {
        if (Working) return;
        Stop.Cancel();
        var stop = (Stop = new()).Token;
        List.ItemsSource = null;
        Do.IsEnabled = false;
        _tick.Start();
        try { await Find(stop); }
        catch (OperationCanceledException) { return; }
        catch (Exception e)
        {
            if (stop.IsCancellationRequested) return;
            if (e is not (System.IO.IOException or UnauthorizedAccessException)) Log.Write(e, Title);
            _tick.Stop();
            Status.Text = "It couldn't be read: " + e.Message;
            return;
        }
        if (stop.IsCancellationRequested) return;
        _tick.Stop();
        Count();
    }

    /// <summary>While files are worked on nothing can be ticked. The list itself stays enabled: Windows' own look of a disabled one is white.</summary>
    private void Busy(bool on)
    {
        Working = on;
        Again.IsEnabled = Above.IsEnabled = List.IsHitTestVisible = !on;
        if (on) Do.IsEnabled = false;
    }

    private async void Work()
    {
        if (Working) return;
        Busy(true);
        try { await Act(); }
        catch (Exception e) { Log.Write(e, Title); Dialog.Tell(this, "It didn't work", e.Message); }
        finally { Busy(false); }
        App.RefreshAll();
        if (IsLoaded) Look();
    }

    protected static string Files(long n) => n == 1 ? "1 file" : $"{n:N0} files";
}
