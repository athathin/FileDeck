using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using DeckUpdates;
using FileDeck.Files;

// Windows' DLLs are never looked for next to the exe
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace FileDeck;

internal static class Program
{
    /// <summary>One FileDeck per user and data folder; a second start tells the first what it was asked for.</summary>
    internal static readonly string Name = "FileDeck-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserName + Paths.Data.ToLowerInvariant())))[..12];

    [STAThread]
    private static int Main(string[] args)
    {
        // a quoted drive root ("C:\") reaches us as C:" (the backslash escaped the quote): make it C:\ again
        args = [.. args.Select(a => a.TrimEnd('"') is var t && t.Length == 2 && t[1] == ':' ? t + "\\" : a)];
        // opened by a program that runs as administrator: FileDeck itself never should, so the desktop starts it again
        // (under another word, for a PC where everything is administrator)
        if (args is [Shell.FolderOpener.Word, ..] && Admin.IsAdmin
            && FolderWindow.AsUser(Environment.ProcessPath!, args.Length > 1 ? $"{Shell.FolderOpener.Again} \"{args[1]}\"" : Shell.FolderOpener.Again)) return 0;
        if (args is [Shell.FolderOpener.Again, ..]) args[0] = Shell.FolderOpener.Word;
        // folders that other programs open: Windows' own pages among them go back to File Explorer
        if (args is [Shell.FolderOpener.Word]) args = [];   // a new window of File Explorer
        else if (args is [Shell.FolderOpener.Word, var asked])
        {
            if (asked.StartsWith("::", StringComparison.Ordinal))
            {
                if (Shell.FolderOpener.PageOf(asked) is not { } page) { Shell.Run.Explorer("shell:" + asked); return 0; }
                args = page.Length == 0 ? [] : [page];
            }
        }
        using var one = new Mutex(true, @"Local\" + Name, out var first);
        if (!first)
        {
            // it may be about to close: then this one takes its place
            for (var i = 0; i < 20; i++)
            {
                if (Tell(args)) return 0;
                try { if (one.WaitOne(100)) { first = true; break; } }
                catch (AbandonedMutexException) { first = true; break; }
            }
            if (!first) return 1;
        }
        if (args.Contains("--quit", StringComparer.OrdinalIgnoreCase)) return 0;
        Start(args);
        return 0;
    }

    // (apart from Main: a second start never loads WPF, which makes it quick)
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void Start(string[] args)
    {
        Prepare(args);
        new App(args).Run();
    }

    internal static void Prepare(string[] args)
    {
        Updater.Init("FileDeck", Paths.Data, args, enabled: !Paths.TestCopy);
        SettingsKit.BeforeUninstall = () => Shell.FolderOpener.Set(false);
    }

    private static bool Tell(string[] args)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", Name, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            pipe.Connect(300);
            AllowSetForegroundWindow(-1);
            // addresses are meant from where the second start was made
            var full = args.Select(a => a.StartsWith("--") || Far.Is(a) || Path.IsPathFullyQualified(a) ? a : Path.GetFullPath(a));
            pipe.Write(Encoding.UTF8.GetBytes(string.Join('\n', full) + "\0"));
            return pipe.ReadByte() == 1;
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException) { return false; }
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int process);
}

/// <summary>FileDeck: the files on this PC. Offline, tabs and two folders side by side.</summary>
internal sealed class App(string[] args) : Application
{
    /// <summary>The window used last is the last one.</summary>
    private static readonly List<MainWindow> Open = [];

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnLastWindowClose;
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/FileDeck;component/Theme.xaml") });
        Updater.Start(this, e.Args, quiet: false, then: Begin);
    }

    private void Begin()
    {
        Ui.DarkTextMenus();
        DispatcherUnhandledException += (_, x) => { Log.Write(x.Exception, "UI"); x.Handled = true; };
        TaskScheduler.UnobservedTaskException += (_, x) => { Log.Write(x.Exception, "Task"); x.SetObserved(); };
        // a folder that is only looked at must stay free to be moved or deleted
        Environment.CurrentDirectory = Environment.SystemDirectory;
        if (Store.Current.Pins is null) Store.Update(s => s.Pins = Paths.TestCopy ? Places.Usual() : Places.ExplorerPins());

        Tags.Load();
        Arc.AskPassword = (name, wrong) => Dispatcher.Invoke(() => Dialog.Password(Open.LastOrDefault(), wrong ? "That password didn't work" : "A password is needed", $"\"{name}\" is locked."));
        _ = Task.Delay(8000).ContinueWith(_ => Arc.Sweep());

        var (path, select) = Asked(args);
        var s = Store.Current;
        var tabs = s.RestoreTabs ? s.Tabs.Where(t => t.Left == Pane.Home || (Arc.Is(t.Left) ? File.Exists(Arc.FileOf(t.Left)) : Far.Is(t.Left)) || Places.KindOf(t.Left) == DriveType.Network || Directory.Exists(t.Left)).ToList() : [];
        // (the one that was in front may stand elsewhere now)
        var front = s.Tab >= 0 && s.Tab < s.Tabs.Count ? Math.Max(0, tabs.IndexOf(s.Tabs[s.Tab])) : 0;
        MainWindow window;
        if (path is null) window = Window(tabs, front);
        else
        {
            window = Window(tabs, front);
            window.OpenHere(path, select);
            Shown(window, path, args);
        }
        _ = Task.Run(Shell.FolderOpener.Follow);
        Updater.AfterStart(window);
        _ = Task.Run(Listen);
        if (Paths.TestCopy && args is ["--pictures", var folder, ..]) _ = window.TakePictures(folder);
    }

    /// <summary>Another program had this folder opened: it may want to name files in it.</summary>
    private static void Shown(MainWindow w, string path, string[] args)
    {
        if (!args.Contains(Shell.FolderOpener.Word) || Far.Is(path)) return;
        var pane = w.ActivePane;
        Shell.FolderOpener.Listen(path, new System.Windows.Interop.WindowInteropHelper(w).Handle, files => pane.Show(path, files));
    }

    /// <summary>A folder to open, and in it a file to select.</summary>
    private static (string? Path, string? Select) Asked(string[] args)
    {
        var i = Array.FindIndex(args, a => a.Equals("--select", StringComparison.OrdinalIgnoreCase));
        if (i >= 0 && i + 1 < args.Length) return (Path.GetDirectoryName(args[i + 1]), args[i + 1]);
        var path = args.FirstOrDefault(a => !a.StartsWith("--"));
        if (path is null || args.Contains("--pictures")) return (null, null);
        return File.Exists(path) ? (Path.GetDirectoryName(path), path) : (path, null);
    }

    private static MainWindow Window(IReadOnlyList<SavedTab> tabs, int current, string? select = null)
    {
        var w = new MainWindow(tabs, current, select);
        w.Activated += (_, _) => { Open.Remove(w); Open.Add(w); };
        w.Closed += (_, _) => Open.Remove(w);
        Open.Add(w);
        w.Show();
        return w;
    }

    public static void NewWindow(string path) => NewWindow(new SavedTab(path));

    public static void NewWindow(SavedTab tab)
    {
        var w = Window([tab], 0);
        w.Activate();
    }

    public static void RefreshAll(bool again = false)
    {
        foreach (var w in Open.ToArray()) { if (again) w.Repaint(); w.RefreshAll(); }
    }

    // ---------- further starts ----------

    private async Task Listen()
    {
        while (true)
            try
            {
                await using var pipe = new NamedPipeServerStream(Program.Name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync();
                var all = new MemoryStream();
                var some = new byte[4096];
                // whoever connects and then says nothing must not keep the others out
                using var patience = new CancellationTokenSource(3000);
                while (await pipe.ReadAsync(some, patience.Token) is > 0 and var n)
                {
                    all.Write(some, 0, n);
                    if (some[n - 1] == 0 || all.Length > 100_000) break;
                }
                var asked = Encoding.UTF8.GetString(all.ToArray()).TrimEnd('\0').Split('\n', StringSplitOptions.RemoveEmptyEntries);
                var taken = await Dispatcher.InvokeAsync(() => Told(asked));
                await pipe.WriteAsync(new[] { (byte)(taken ? 1 : 0) });
                await pipe.FlushAsync();
            }
            catch (Exception e) when (e is IOException or OperationCanceledException) { }
            catch (Exception e) { Log.Write(e, "Pipe"); await Task.Delay(1000); }
    }

    private bool Told(string[] asked)
    {
        if (asked.Contains("--quit", StringComparer.OrdinalIgnoreCase))
        {
            Dispatcher.BeginInvoke(() => { foreach (var w in Open.ToArray()) w.Close(); });
            return true;
        }
        if (Open.Count == 0) return false;   // closing: the other one starts by itself
        BarNames.TryAgain();
        var (path, select) = Asked(asked);
        // Win+E again means another window, as it always did
        if (path is null || Store.Current.NewWindow)
        {
            var w = Window([new SavedTab(path ?? Pane.Home)], 0, select);
            w.Front();
            if (path is not null) Shown(w, path, asked);
            return true;
        }
        Open[^1].OpenHere(path, select);
        Open[^1].Front();
        Shown(Open[^1], path, asked);
        return true;
    }
}
