using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace FileDeck;

/// <summary>Where FileDeck keeps its things: %AppData%\FileDeck, or FILEDECK_DATA (a test copy).</summary>
internal static class Paths
{
    private static readonly string? Test = Environment.GetEnvironmentVariable("FILEDECK_DATA") is { Length: > 0 } d ? d : null;
    public static readonly string Data = Test ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FileDeck");
    public static bool TestCopy => Test is not null;
    public static string Settings => Path.Combine(Data, "settings.json");
    public static string LogFile => Path.Combine(Data, "log.txt");
}

internal static class Log
{
    private static readonly Lock Gate = new();

    public static void Write(Exception e, string where)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Paths.Data);
                var info = new FileInfo(Paths.LogFile);
                if (info.Exists && info.Length > 512 * 1024) info.Delete();
                File.AppendAllText(Paths.LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {where}: {e}{Environment.NewLine}");
            }
        }
        catch { }
    }
}

internal enum View { Details, Medium, Large, Huge, List, Small }
/// <summary>From Created on they are columns one can add; from Taken on they are read from the files themselves.</summary>
internal enum SortBy { Name, Modified, Type, Size, Where, Created, Taken, Dimensions, Length, Title, Artist, Album, Track, Genre, Year, Rate, Camera, Author, Pages, Keywords }

/// <summary>When copies are read back and compared.</summary>
internal enum Checking { Sticks, Always, Never }

internal enum GroupBy { None, Type, Modified, Size, Letter }

/// <summary>How a folder is shown. Groups and columns are for the view with details; the columns are one bit for each <see cref="SortBy"/>.</summary>
internal sealed record Look(View View = View.Details, SortBy Sort = SortBy.Name, bool Down = false, GroupBy Group = GroupBy.None, int Columns = Look.Usual)
{
    public const int Usual = 1 << (int)SortBy.Modified | 1 << (int)SortBy.Type | 1 << (int)SortBy.Size;
    public bool Has(SortBy column) => (Columns & 1 << (int)column) != 0;
}

/// <summary>What a tab shows: one folder, or two side by side.</summary>
internal sealed record SavedTab(string Left, string? Right = null);

internal sealed class Settings
{
    public bool ShowHidden { get; set; }
    public bool ShowSystem { get; set; }
    public bool ShowExtensions { get; set; } = true;
    public bool FoldersFirst { get; set; } = true;
    public bool RestoreTabs { get; set; } = true;
    public bool NewWindow { get; set; }
    public bool AskBeforeRecycling { get; set; }
    public Checking CheckCopies { get; set; }
    public bool OpenArchives { get; set; } = true;
    public bool FolderSizes { get; set; } = true;
    public bool TickBoxes { get; set; }
    public bool PreviewOpen { get; set; } = true;
    public double PreviewWidth { get; set; } = 300;
    public bool SidebarOff { get; set; }
    public double SidebarWidth { get; set; } = 210;
    public double Width { get; set; } = 1240;
    public double Height { get; set; } = 780;
    public bool Maximized { get; set; }
    /// <summary>The look of every folder that has none of its own.</summary>
    public Look Look { get; set; } = new();
    public Dictionary<string, Look> Looks { get; set; } = [];
    /// <summary>Null until the first start has filled it.</summary>
    public List<string>? Pins { get; set; }
    public List<string> Recent { get; set; } = [];
    public List<SavedTab> Tabs { get; set; } = [];
    public int Tab { get; set; }
    /// <summary>How fast copying and deleting went, by the drives.</summary>
    public Dictionary<string, double[]> Speeds { get; set; } = [];
    public Dictionary<string, List<SavedTab>> Workspaces { get; set; } = [];
}

internal static class Store
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static Settings Current => field ??= Read();

    private static Settings Read()
    {
        try
        {
            if (DeckUpdates.SafeFile.Load(Paths.Settings, f => JsonSerializer.Deserialize<Settings>(File.ReadAllText(f))) is { } s) return s;
        }
        catch (Exception e) { Log.Write(e, "Settings"); }
        // the first start: hidden files and extensions as File Explorer has them
        var first = new Settings();
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
            first.ShowHidden = k?.GetValue("Hidden") is 1;
            first.ShowExtensions = k?.GetValue("HideFileExt") is 0;
        }
        catch { }
        return first;
    }

    // (jobs note how fast they were from threads of their own, while the window changes something)
    private static readonly Lock Gate = new();

    public static void Update(Action<Settings> change)
    {
        lock (Gate)
        {
            change(Current);
            try
            {
                Directory.CreateDirectory(Paths.Data);
                DeckUpdates.SafeFile.Write(Paths.Settings, JsonSerializer.Serialize(Current, Json));
            }
            catch (Exception e) { Log.Write(e, "Settings save"); }
        }
    }

    public static Look LookOf(string path) => Current.Looks.GetValueOrDefault(path.ToLowerInvariant()) ?? Current.Look;

    /// <summary>Remembers how one folder is shown. The oldest ones are forgotten after 300.</summary>
    public static void SetLook(string path, Look look) => Update(s =>
    {
        var key = path.ToLowerInvariant();
        s.Looks.Remove(key);
        if (look == s.Look) return;
        while (s.Looks.Count >= 300) s.Looks.Remove(s.Looks.Keys.First());
        s.Looks[key] = look;
    });

    public static void Visited(string path) => Update(s =>
    {
        s.Recent.RemoveAll(p => p.Equals(path, StringComparison.OrdinalIgnoreCase));
        s.Recent.Insert(0, path);
        if (s.Recent.Count > 12) s.Recent.RemoveRange(12, s.Recent.Count - 12);
    });
}

/// <summary>Sizes, counts and dates as people read them.</summary>
internal static class Fmt
{
    public static string Size(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        string[] units = ["KB", "MB", "GB", "TB", "PB"];
        double v = bytes;
        var i = -1;
        do { v /= 1024; i++; } while (v >= 1024 && i < units.Length - 1);
        return (v >= 100 ? v.ToString("0") : v >= 10 ? v.ToString("0.0") : v.ToString("0.00")) + " " + units[i];
    }

    public static string Items(long n) => n == 1 ? "1 item" : n.ToString("N0") + " items";

    public static string Date(DateTime t) => t.Year < 1970 ? "" : t.ToString("yyyy-MM-dd HH:mm");
}
